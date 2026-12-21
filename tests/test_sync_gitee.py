"""Test real Git operations against two isolated local repos. All web calls are simulated."""
import os
import subprocess
import sys
import tempfile
import unittest
import urllib.parse
from collections import Counter
from datetime import datetime, timezone
from email.parser import BytesParser
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))
import sync_gitee as m  # noqa: E402

TAG = "v1.2.3"


def packages(tag):
    exe, portable, sums = m.filenames(tag)
    files = {exe: b"example installer", portable: b"example ZIP"}
    files[sums] = "".join(f"{m.digest(b).upper()}  {n}\r\n" for n, b in files.items()).encode()
    return files


class Safeguards(unittest.TestCase):
    def test_bad_refs(self):
        for tag in ("main", "-u", "v1.2.3/secret", "v1.2.3\n", "v1.2.3;echo", "../v1.0.0"):
            with self.subTest(tag=tag), self.assertRaises(m.MirrorError):
                m.filenames(tag)

    def test_untrusted_package(self):
        for bad in (b"", b"truncated"):
            items = packages(TAG)
            items[m.filenames(TAG)[0]] = bad
            with self.assertRaises(m.MirrorError):
                m.verify_packages(TAG, items)

    def test_manifest_ambiguity(self):
        for bad in (b"", b"incorrect\n", packages(TAG)[m.SUMS] * 2):
            with self.assertRaises(m.MirrorError):
                m.verify_packages(TAG, {**packages(TAG), m.SUMS: bad})

    def test_absent_release(self):
        for raw in (None, b"null"):
            with patch.object(m, "request", return_value=raw):
                self.assertIsNone(m.gitee_release(TAG))
        with patch.object(m, "request", return_value=b"{}"), self.assertRaises(m.MirrorError):
            m.gitee_release(TAG)

    def test_no_creds_no_write(self):
        with patch.object(os, "environ", {}), self.assertRaisesRegex(m.MirrorError, "GITEE_TOKEN"):
            m.sync(TAG, apply=True)

    def test_draft_or_missing_file(self):
        for draft in (True, False):
            with patch.object(m, "read_json", return_value={"draft": draft, "tag_name": TAG, "assets": []}):
                with self.assertRaises(m.MirrorError):
                    m.github_files(TAG)

    def test_schedule(self):
        now = datetime.now(timezone.utc).isoformat()
        rows = [dict(tag_name=TAG, published_at=now, draft=False),
                dict(tag_name="v1.0.0", published_at="2001-01-01T00:00:00Z", draft=False),
                dict(tag_name="v1.2.4", published_at=now, draft=True)]
        with patch.object(m, "read_json", return_value=rows), patch.object(m, "gitee_release", return_value=None), \
                patch.object(m, "sync") as run:
            m.catch_up(True)
            run.assert_called_once_with(TAG, apply=True)


class MirrorIntegration(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        root = Path(tmp.name)
        self.src, self.dst = root / "source.git", root / "dest.git"
        self.git(root, "init", "--quiet", "--initial-branch=main", str(self.src))
        self.git(self.src, "commit", "--allow-empty", "-qm", "base")
        self.base = self.git(self.src, "rev-parse", "HEAD")
        self.git(root, "clone", "-q", "--bare", str(self.src), str(self.dst))
        self.git(self.src, "commit", "--allow-empty", "-qm", "new release")
        self.commit = self.git(self.src, "rev-parse", "HEAD")
        self.git(self.src, "tag", "-a", TAG, "-m", "annotated")
        self.git(self.src, "commit", "--allow-empty", "-qm", "unreleased work")
        self.files = packages(TAG)
        self.gh = dict(tag_name=TAG, name="Example", draft=False, body="Notes",
                       assets=[dict(name=n, state="uploaded", size=len(b), digest="sha256:" + m.digest(b))
                               for n, b in self.files.items()])
        self.ge, self.attached, self.posts = None, {}, Counter()
        self.lost_reply = False
        for mock in (patch.object(m, "GH", self.src.with_suffix("").as_uri()),
                     patch.object(m, "GE", self.dst.with_suffix("").as_uri()),
                     patch.object(m, "read_json", self.read), patch.object(m, "request", self.http),
                     patch.object(os, "environ", {**os.environ, "GITEE_TOKEN": "test-only"})):
            mock.start()
            self.addCleanup(mock.stop)

    @staticmethod
    def git(root, *args):
        command = ["git", "-c", "user.name=Test", "-c", "user.email=test@example.invalid",
                   "-c", "commit.gpgsign=false", "-c", "tag.gpgSign=false", *args]
        return subprocess.check_output(command, cwd=root, text=True).strip()

    def read(self, url, **kwargs):
        if url == m.GH_API + "/releases/tags/" + TAG:
            return self.gh
        self.assertEqual(url, m.GE_API + "/releases/tags/" + TAG)
        return self.ge

    def http(self, url, *, data=None, content_type=None, **kwargs):
        if data is None:
            name = url.split("/")[-1]
            if url == f"{m.GH}/releases/download/{TAG}/{name}":
                return self.files[name]
            self.assertEqual(url, f"{m.GE}/releases/download/{TAG}/{name}")
            return self.attached[name]
        if url == m.GE_API + "/releases":
            payload = urllib.parse.parse_qs(data.decode())
            self.assertEqual(payload["target_commitish"], [self.commit])
            self.assertEqual(payload["tag_name"], [TAG])
            self.assertEqual(payload["access_token"], ["test-only"])
            self.ge = {"id": 42, "tag_name": TAG, "assets": []}
            self.posts["release"] += 1
        else:
            self.assertEqual(url, m.GE_API + "/releases/42/attach_files")
            parts = BytesParser().parsebytes(f"Content-Type: {content_type}\r\n\r\n".encode() + data).get_payload()
            self.assertEqual(parts[0].get_payload(), "test-only")
            name = parts[1].get_filename()
            self.assertEqual(parts[1].get_param("name", header="Content-Disposition"), "file")
            self.attached[name] = parts[1].get_payload(decode=True)
            self.ge["assets"].append(dict(name=name, browser_download_url=f"{m.GE}/releases/download/{TAG}/{name}"))
            self.posts[name] += 1
        if self.lost_reply:
            raise m.MirrorError("simulated network failure after server accepted write")
        return b"{}"

    def test_first_publish_and_replay(self):
        self.lost_reply = True
        m.sync(TAG, apply=True, expected_sha=self.commit)
        m.sync(TAG, apply=True)
        self.assertEqual(self.posts, Counter(["release", *self.files]))
        self.assertEqual(self.attached, self.files)
        self.assertEqual(self.git(self.dst, "rev-parse", TAG), self.git(self.src, "rev-parse", TAG))
        self.assertEqual(self.git(self.dst, "rev-parse", "main"), self.commit)

    def test_repair_one_file_without_rewinding(self):
        m.sync(TAG, apply=True)
        self.git(self.src, "push", "-q", str(self.dst), "main")
        head = self.git(self.dst, "rev-parse", "main")
        self.ge["assets"] = [a for a in self.ge["assets"] if a["name"] != m.SUMS]
        self.posts.clear()
        m.sync(TAG, apply=True)
        self.assertEqual(self.posts, Counter([m.SUMS]))
        self.assertEqual(self.git(self.dst, "rev-parse", "main"), head)

    def test_conflict_before_push(self):
        self.ge = {"id": 42, "tag_name": TAG, "assets": [
            dict(name=m.SUMS, browser_download_url=f"{m.GE}/releases/download/{TAG}/{m.SUMS}")]}
        self.attached[m.SUMS] = b"other"
        with self.assertRaisesRegex(m.MirrorError, "Conflicting Gitee asset"):
            m.sync(TAG, apply=True)
        self.assertEqual(self.git(self.dst, "rev-parse", "main"), self.base)
        self.assertFalse(self.posts)

    def test_conflicting_tag(self):
        self.git(self.dst, "tag", TAG, self.base)
        with self.assertRaisesRegex(m.MirrorError, "Conflicting Gitee tag"):
            m.sync(TAG, apply=True)
        self.assertEqual(self.git(self.dst, "rev-parse", TAG), self.base)
        self.assertFalse(self.posts)

    def test_dry_run_and_wrong_sha(self):
        m.sync(TAG)
        with self.assertRaisesRegex(m.MirrorError, "tag changed"):
            m.sync(TAG, apply=True, expected_sha=self.base)
        self.assertEqual(self.git(self.dst, "rev-parse", "main"), self.base)
        self.assertFalse(self.posts)

    def test_diverged_main(self):
        self.git(self.src, "switch", "-qc", "side", self.base)
        self.git(self.src, "commit", "--allow-empty", "-qm", "independent")
        self.git(self.src, "push", "-q", str(self.dst), "side:main")
        with self.assertRaisesRegex(m.MirrorError, "diverged"):
            m.sync(TAG, apply=True)
        self.assertFalse(self.posts)


if __name__ == "__main__":
    unittest.main(buffer=True, verbosity=2)
