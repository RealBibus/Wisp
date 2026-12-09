const fs = require('fs');
const f = 'wisp/Wisp.Messenger/Services/HostControlService.cs';
let s = fs.readFileSync(f, 'utf8');
const lines = s.split('\n');
for (let i = 0; i < lines.length; i++) {
  const m = lines[i].match(/^(\s+)C:(\\.+?),?$/);
  if (m) lines[i] = m[1] + '@"C:' + m[2];
}
fs.writeFileSync(f, lines.join('\n'));
console.log(lines.slice(142, 150).join('\n'));
