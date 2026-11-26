const { chromium } = require('playwright');
const fs = require('fs');
(async () => {
  const [svgPath, outPath, w, h] = process.argv.slice(2);
  const svg = fs.readFileSync(svgPath, 'utf8');
  const browser = await chromium.launch();
  const page = await browser.newPage({ viewport: { width: +w, height: +h }, deviceScaleFactor: 1 });
  await page.setContent(`<html><body style="margin:0;background:transparent">${svg}</body></html>`);
  await page.waitForTimeout(300);
  await page.screenshot({ path: outPath, omitBackground: true, clip: { x: 0, y: 0, width: +w, height: +h } });
  await browser.close();
})();
