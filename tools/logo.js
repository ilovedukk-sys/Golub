// Рисует картинки приложения из src/Golub.App/Assets/dove.svg.
// Запуск: npm install playwright && node tools/logo.js
const { chromium } = require('playwright');
const fs = require('fs');
const path = require('path');

const folder = path.join(__dirname, '..', 'src', 'Golub.App', 'Assets');
const dove = fs.readFileSync(path.join(folder, 'dove.svg'), 'utf8');

// Имя, размер при масштабе 2.4 и доля, которую занимает голубь. Фон прозрачный: на плитке его закрашивает система.
const pictures = [
  ['Logo', 360, 360, 0.55],
  ['SmallLogo', 106, 106, 0.8],
  ['Square71x71Logo', 170, 170, 0.7],
  ['WideLogo', 744, 360, 0.55],
  ['StoreLogo', 120, 120, 0.8],
  // Рядом с этими система рисует число. По фото с телефона на маленькой плитке (170 точек) она отводит 11 % ширины
  // слева, 8 % перед числом и 16 % на цифру, поэтому для «99+» нужен голубь поменьше.
  ['Dove40', 40, 40, 1], // маленькая плитка, больше 99
  ['Dove72', 72, 72, 1], // маленькая плитка
  ['Dove110', 110, 110, 1], // средняя, больше 99, и широкая
  ['Dove152', 152, 152, 1], // средняя
  ['BadgeLogo', 58, 58, 1], // экран блокировки: точки могут быть только белыми, поэтому глаз убираем
  ['SplashScreen', 1152, 1920, 0.4],
];

(async () => {
  const browser = await chromium.launch();
  for (const [name, width, height, share] of pictures) {
    const page = await browser.newPage({ viewport: { width, height } });
    const side = Math.round(Math.min(width, height) * share);
    await page.setContent(`<body style="margin:0;display:flex;align-items:center;justify-content:center;height:100vh">
      <div style="width:${side}px;height:${side}px">${name === 'BadgeLogo' ? dove.replace(/<circle.*?\/>/, '') : dove}</div></body>`);
    await page.screenshot({ path: path.join(folder, `${name}.scale-240.png`), omitBackground: true });
    await page.close();
  }
  await browser.close();
})();
