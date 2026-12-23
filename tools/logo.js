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
  // Рядом с этими система рисует число: в имени плитка (маленькая или средняя) и сколько в числе знаков.
  // По двум фото с телефона 480×800, где маленькая плитка — около 107 точек экрана: картинка выводится точка в точку,
  // масштаб 2.4 не учитывается; шире 60 % плитки она не бывает. 13 % ширины уходит слева, 8 % — перед числом,
  // по 16 % — на цифру и 9 % — на плюс. Полоса для «99+» уже, чем выше: так она останется узкой, даже если
  // телефон с другим экраном подгонит её по высоте.
  ['DoveSmall1', 52, 52, 1],
  ['DoveSmall2', 38, 38, 1],
  ['DoveSmall3', 28, 40, 1],
  ['DoveMedium1', 110, 110, 1], // и широкая плитка
  ['DoveMedium2', 80, 80, 1],
  ['DoveMedium3', 60, 84, 1],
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
