'use strict';

// Panel fixtures mount their own scripts and intercept only the API calls under test.
module.exports = function isolatedPanelHtml(source) {
  return source.replace(/<script\b[^>]*>[\s\S]*?<\/script>/gi, '')
    .replace('</body>', () => '<script>' + require('node:fs').readFileSync(require('node:path').join(__dirname, '../web/panel-watch.js'),'utf8') + '</script></body>')
    .replace(/<link\b[^>]*\brel\s*=\s*["']stylesheet["'][^>]*>/gi, '');
};
