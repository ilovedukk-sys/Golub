// Рисует картинки приложения из src/Strizh.App/Assets/swift.svg.
// Запуск: npm install playwright && node tools/strizh/logo.js
const { chromium } = require('playwright');
const fs = require('fs');
const path = require('path');

const folder = path.join(__dirname, '..', '..', 'src', 'Strizh.App', 'Assets');
const swift = fs.readFileSync(path.join(folder, 'swift.svg'), 'utf8');

// Имя, размер при масштабе 2.4 и доля, которую занимает стриж. Фон прозрачный: на плитке его закрашивает система.
const pictures = [
  ['Logo', 360, 360, 0.6],
  ['SmallLogo', 106, 106, 0.85],
  ['Square71x71Logo', 170, 170, 0.75],
  ['StoreLogo', 120, 120, 0.85],
  ['SplashScreen', 1152, 1920, 0.4],
];

(async () => {
  const browser = await chromium.launch();
  for (const [name, width, height, share] of pictures) {
    const page = await browser.newPage({ viewport: { width, height } });
    const side = Math.round(Math.min(width, height) * share);
    await page.setContent(`<body style="margin:0;display:flex;align-items:center;justify-content:center;height:100vh">
      <div style="width:${side}px;height:${side}px">${swift}</div></body>`);
    await page.screenshot({ path: path.join(folder, `${name}.scale-240.png`), omitBackground: true });
    await page.close();
  }
  await browser.close();
})();
