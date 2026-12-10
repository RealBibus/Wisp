import sharp from 'sharp';
import fs from 'fs';
import path from 'path';

const srcDir = 'C:/GoPing/GoPing/WispEmojiPack';
const outDir = 'C:/GoPing/GoPing/scratchpad/sticker-convert/png';
fs.mkdirSync(outDir, { recursive: true });

const files = fs.readdirSync(srcDir).filter((f) => f.toLowerCase().endsWith('.svg')).sort((a, b) =>
  a.localeCompare(b, 'en', { sensitivity: 'base' }));

const catalog = [];
let done = 0;
for (const file of files) {
  const base = file.replace(/\.svg$/i, '');
  const outFile = base.replace(/[^a-z0-9 ()'-]/gi, '_') + '.png';
  try {
    await sharp(path.join(srcDir, file), { density: 96 })
      .resize(128, 128, { fit: 'contain', background: { r: 0, g: 0, b: 0, alpha: 0 } })
      .png()
      .toFile(path.join(outDir, outFile));
    catalog.push({ file: outFile, name: base });
  } catch (e) {
    console.error('FAIL', file, e.message);
  }
  done++;
  if (done % 500 === 0) console.log('progress', done);
}
fs.writeFileSync(path.join(outDir, 'catalog.json'), JSON.stringify(catalog));
console.log('converted', catalog.length, 'of', files.length);
