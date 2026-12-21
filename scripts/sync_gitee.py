"""One-way release mirror. Only --apply permits writes. Python 3.10+, Git, no pip."""
import argparse
import base64
import hashlib
import http.client
import json
import os
import re
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from datetime import datetime, timedelta, timezone

SOURCE = "qiap/TiaPortalSourceBridge"
DEST = "qapqapqap/TiaPortalSourceBridge"
GH = "https://github.com/" + SOURCE
GE = "https://gitee.com/" + DEST
GH_API = "https://api.github.com/repos/" + SOURCE
GE_API = "https://gitee.com/api/v5/repos/" + DEST
MAIN = "refs/heads/main"
SUMS = "SHA256SUMS.txt"
MAX_SIZE = 100 * 1024 * 1024
TAG = re.compile(r"v[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9]+(?:[.-][A-Za-z0-9]+)*)?")
TRANSIENT = (408, 425, 429, 500, 502, 503, 504)


class MirrorError(RuntimeError):
    pass


class SafeRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        if req.get_method() != "GET" or not newurl.startswith("https://"):
            raise MirrorError("Unexpected redirect during a write or to HTTP")
        return super().redirect_request(req, fp, code, msg, headers, newurl)


def request(url, *, data=None, content_type=None, missing_ok=False, limit=MAX_SIZE):
    """Only retry reads. No bearer headers on redirects or public downloads."""
    req = urllib.request.Request(url, data=data, headers={"User-Agent": "TIA-Bridge-release-sync"})
    if content_type:
        req.add_header("Content-Type", content_type)
    if url.startswith(GH_API + "/") and os.getenv("GH_TOKEN"):
        req.add_unredirected_header("Authorization", "Bearer " + os.environ["GH_TOKEN"])
    tries = 4 if data is None else 1
    location = urllib.parse.urlsplit(url).path
    for attempt in range(tries):
        try:
            with urllib.request.build_opener(SafeRedirect).open(req, timeout=90) as r:
                result = r.read(limit + 1)
                if len(result) > limit:
                    raise MirrorError("Response too large: " + location)
                return result
        except urllib.error.HTTPError as exc:
            if exc.code == 404 and missing_ok:
                return None
            problem = "HTTP " + str(exc.code)
            if exc.code not in TRANSIENT:
                break
        except (OSError, http.client.HTTPException) as exc:
            problem = type(exc).__name__
        if attempt + 1 < tries:
            time.sleep(2 ** (attempt + 1))
    raise MirrorError(f"{problem} at {location}")


def read_json(url, *, missing_ok=False):
    raw = request(url, missing_ok=missing_ok, limit=8 * 1024 * 1024)
    if raw is None:
        return None
    try:
        return json.loads(raw)
    except ValueError:
        raise MirrorError("Expected JSON from " + urllib.parse.urlsplit(url).path) from None


def filenames(tag):
    if not TAG.fullmatch(tag) or len(tag) > 90:
        raise MirrorError("Expected a release tag like v4.22.0")
    stem = "TiaPortalSourceBridge-" + tag[1:]
    return (stem + "-Setup.exe", stem + "-Portable.zip", SUMS)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def verify_packages(tag, files):
    setup, portable, _ = filenames(tag)
    manifest = {}
    for line in files[SUMS].decode("utf-8-sig").splitlines():
        if not line.strip():
            continue
        m = re.fullmatch(r"([a-fA-F0-9]{64})[ \t]+\*?([^/\\]+)", line)
        if not m or m[2] in manifest:
            raise MirrorError("Invalid or duplicate SHA256SUMS.txt entry")
        manifest[m[2]] = m[1].lower()
    for name in (setup, portable):
        if not files[name] or digest(files[name]) != manifest.get(name):
            raise MirrorError("Missing or mismatched SHA-256: " + name)


def github_files(tag, wait=False):
    names = filenames(tag)
    for delay in ([0, 10, 30, 60, 120] if wait else [0]):
        if delay:
            print(f"Waiting {delay}s for GitHub release assets", flush=True)
            time.sleep(delay)
        rel = read_json(GH_API + "/releases/tags/" + tag, missing_ok=True)
        if rel and (rel.get("draft", True) or rel.get("tag_name") != tag):
            raise MirrorError("Not the requested published GitHub release")
        assets = {a["name"]: a for a in (rel or {}).get("assets", []) if a.get("state") == "uploaded"}
        if all(n in assets for n in names):
            break
    else:
        raise MirrorError("Missing GitHub release or assets: " + ", ".join(n for n in names if n not in assets))
    files = {}
    for name in names:
        asset = assets[name]
        if not 0 < asset["size"] <= MAX_SIZE:
            raise MirrorError("Empty or oversized asset: " + name)
        # Construct the URL locally. Never execute or unpack an attachment.
        data = request(f"{GH}/releases/download/{tag}/{name}")
        if len(data) != asset["size"] or (asset.get("digest") and asset["digest"] != "sha256:" + digest(data)):
            raise MirrorError("GitHub release integrity check failed: " + name)
        files[name] = data
    verify_packages(tag, files)
    return rel, files


def gitee_release(tag):
    # Depending on the Gitee deployment a missing release returns 404 or HTTP 200 + null.
    rel = read_json(GE_API + "/releases/tags/" + tag, missing_ok=True)
    if rel is not None and (not isinstance(rel, dict) or rel.get("tag_name") != tag
                            or not isinstance(rel.get("id"), int)):
        raise MirrorError("Unexpected Gitee release response")
    return rel


def missing_files(tag, rel, files):
    """Validate all existing names before any write. Ignore auto-generated archives."""
    missing = []
    for name, wanted in files.items():
        hits = [a for a in (rel or {}).get("assets", []) if a["name"] == name]
        if not hits:
            missing.append(name)
            continue
        url = f"{GE}/releases/download/{tag}/{name}"
        if len(hits) != 1 or hits[0]["browser_download_url"] != url or digest(request(url)) != digest(wanted):
            raise MirrorError("Conflicting Gitee asset, refusing overwrite: " + name)
    return missing


def git(folder, *args, token=None, check_ancestor=False):
    env = os.environ.copy()
    for key in ("GH_TOKEN", "GITEE_TOKEN", "GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE"):
        env.pop(key, None)
    env.update(GIT_TERMINAL_PROMPT="0", GCM_INTERACTIVE="Never")
    if token:
        # Only send auth to this repository. Never put the secret in argv, git config files or logs.
        user = DEST.split("/")[0]
        auth = base64.b64encode(f"{user}:{token}".encode()).decode()
        env.update(GIT_CONFIG_COUNT="1", GIT_CONFIG_KEY_0=f"http.{GE}.git.extraHeader",
                   GIT_CONFIG_VALUE_0="Authorization: Basic " + auth)
    cmd = ["git", "-c", "credential.helper=", "-c", "http.followRedirects=false", *args]
    p = subprocess.run(cmd, cwd=folder, env=env, capture_output=True, timeout=150)
    if check_ancestor and p.returncode in (0, 1):
        return p.returncode == 0
    if p.returncode:
        # A remote can echo arbitrary content, including credentials.
        raise MirrorError(f"git {args[0]} failed ({p.returncode}). Check connectivity, permissions and refs.")
    return p.stdout.decode().strip()


def remote_refs(folder, tag_ref):
    raw = git(folder, "ls-remote", "--refs", GE + ".git", MAIN, tag_ref)
    return {ref: oid for oid, ref in (line.split() for line in raw.splitlines())}


def plan_source(folder, tag, expected_sha):
    ref = "refs/tags/" + tag
    git(folder, "init", "--bare", "--quiet")
    git(folder, "fetch", "--quiet", "--no-tags", GH + ".git", ref + ":" + ref)
    oid = git(folder, "rev-parse", "--verify", ref)
    commit = git(folder, "rev-parse", "--verify", ref + "^{commit}")
    if expected_sha and expected_sha != commit:
        raise MirrorError("GitHub release tag changed since publication")
    remote = remote_refs(folder, ref)
    if ref in remote and remote[ref] != oid:
        raise MirrorError("Conflicting Gitee tag. No tags will be replaced.")
    if MAIN not in remote:
        raise MirrorError("Gitee main branch missing")
    updates = []
    if remote[MAIN] != commit:
        git(folder, "fetch", "--quiet", "--no-tags", GE + ".git", MAIN)
        if git(folder, "merge-base", "--is-ancestor", remote[MAIN], commit, check_ancestor=True):
            updates.append(commit + ":" + MAIN)
        elif not git(folder, "merge-base", "--is-ancestor", commit, remote[MAIN], check_ancestor=True):
            raise MirrorError("Gitee main has diverged. Resolve manually, no force push.")
    if ref not in remote:
        updates.append(ref + ":" + ref)
    return ref, oid, commit, updates


def create_release(token, rel, commit):
    tag = rel["tag_name"]
    fields = {"access_token": token, "tag_name": tag, "target_commitish": commit,
              "name": rel.get("name") or tag, "body": rel.get("body") or f"{GH}/releases/tag/{tag}",
              "prerelease": str(bool(rel.get("prerelease"))).lower()}
    request(GE_API + "/releases", data=urllib.parse.urlencode(fields).encode(),
            content_type="application/x-www-form-urlencoded")


def upload_file(token, release_id, name, data):
    boundary = uuid.uuid4().hex
    prefix = (f'--{boundary}\r\nContent-Disposition: form-data; name="access_token"\r\n\r\n'
              f'{token}\r\n--{boundary}\r\nContent-Disposition: form-data; name="file"; filename="{name}"\r\n'
              'Content-Type: application/octet-stream\r\n\r\n').encode()
    request(f"{GE_API}/releases/{release_id}/attach_files",
            data=prefix + data + f"\r\n--{boundary}--\r\n".encode(),
            content_type="multipart/form-data; boundary=" + boundary)


def write_once(tag, operation, name=None):
    """Check outcome after a timeout before reporting failure. Never blindly repeat a POST."""
    failure = None
    try:
        operation()
    except MirrorError as exc:
        failure = exc
    for pause in (0, 2, 5, 10):
        if pause:
            time.sleep(pause)
        rel = gitee_release(tag)
        if rel and (not name or any(a["name"] == name for a in rel["assets"])):
            return rel
    raise failure or MirrorError("Gitee did not confirm " + (name or tag))


def publish(folder, plan, token, gh, ge, files, missing):
    ref, oid, commit, updates = plan
    tag = gh["tag_name"]
    # Authenticate even on a no-op manual run, without creating a test tag or release.
    options = [] if updates else ["--dry-run"]
    try:
        git(folder, "push", "--no-follow-tags", *options,
            GE + ".git", *(updates or [ref + ":" + ref]), token=token)
    except MirrorError:
        if not updates:
            raise
        # A lost push response may still mean the remote committed the requested refs.
        remote = remote_refs(folder, ref)
        if any(remote.get(spec.split(":")[1]) != (oid if spec.endswith(":" + ref) else commit)
               for spec in updates):
            raise
    remote = remote_refs(folder, ref)
    if remote.get(ref) != oid or (commit + ":" + MAIN in updates and remote.get(MAIN) != commit):
        raise MirrorError("Gitee ref verification failed")
    if ge is None:
        ge = write_once(tag, lambda: create_release(token, gh, commit))
    for name in missing:
        if any(a["name"] == name for a in ge["assets"]):
            continue
        print("Upload " + name, flush=True)
        ge = write_once(tag, lambda: upload_file(token, ge["id"], name, files[name]), name)
    if missing and missing_files(tag, gitee_release(tag), files):
        raise MirrorError("Gitee asset verification incomplete")


def sync(tag, *, apply=False, expected_sha="", verify=False):
    names = filenames(tag)
    if verify and apply:
        raise MirrorError("Verification cannot write to Gitee")
    token = os.getenv("GITEE_TOKEN") if apply else None
    if apply and not token:
        raise MirrorError("Configure GITEE_TOKEN in GitHub Actions secrets first")
    if verify:
        # Read-only path also works when the anonymous GitHub REST quota is exhausted.
        files = {n: request(f"{GH}/releases/download/{tag}/{n}") for n in names}
        verify_packages(tag, files)
        gh = None
    else:
        gh, files = github_files(tag, wait=bool(expected_sha))
    with tempfile.TemporaryDirectory(prefix="tia-mirror-") as folder:
        plan = plan_source(folder, tag, expected_sha)
        ge = gitee_release(tag)
        missing = missing_files(tag, ge, files)
        print(f"{tag} @ {plan[2]} | refs to update: {len(plan[3])} | "
              f"create release: {ge is None} | missing: {', '.join(missing) or 'none'}", flush=True)
        if verify and (plan[3] or missing or not ge):
            raise MirrorError("Gitee mirror is incomplete")
        if apply:
            publish(folder, plan, token, gh, ge, files, missing)
    if apply or verify:
        print(f"Verified {GE}/releases/tag/{tag}")
        for name in names:
            print(digest(files[name]), name)
    else:
        print("Dry run: no writes")


def catch_up(apply):
    # A scheduled run repairs recent, incomplete releases. No backfill of old version history.
    recent = datetime.now(timezone.utc) - timedelta(days=7)
    releases = read_json(GH_API + "/releases?per_page=100")
    errors = []
    for item in reversed(releases):
        tag = item["tag_name"]
        if (item["draft"] or not TAG.fullmatch(tag) or not item["published_at"]
                or datetime.fromisoformat(item["published_at"].replace("Z", "+00:00")) < recent):
            continue
        try:
            ge = gitee_release(tag)
            if ge and set(filenames(tag)).issubset({a["name"] for a in ge["assets"]}):
                continue
            sync(tag, apply=apply)
        except MirrorError as exc:
            errors.append(f"{tag}: {exc}")
    if errors:
        raise MirrorError("; ".join(errors))
    print("Recent release check finished")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    target = parser.add_mutually_exclusive_group(required=True)
    target.add_argument("--tag")
    target.add_argument("--catch-up", action="store_true")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--apply", action="store_true")
    mode.add_argument("--verify", action="store_true", help="Compare public mirrors without REST credentials")
    args = parser.parse_args()
    if args.catch_up:
        if args.verify:
            parser.error("--verify requires --tag")
        catch_up(args.apply)
    else:
        sync(args.tag, apply=args.apply, expected_sha=os.getenv("RELEASE_SHA", ""), verify=args.verify)


if __name__ == "__main__":
    try:
        main()
    except (MirrorError, subprocess.TimeoutExpired, OSError, UnicodeError, KeyError, TypeError) as error:
        print("Sync failed:", str(error) if isinstance(error, MirrorError) else type(error).__name__, file=sys.stderr)
        sys.exit(1)
