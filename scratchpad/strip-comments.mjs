import fs from 'fs';

function collapseBlanks(text) {
  return text.replace(/\n[ \t]*\n([ \t]*\n)+/g, '\n\n').replace(/\n{3,}/g, '\n\n');
}

// Generic C-style comment stripper with string/char/template/regex awareness.
function stripCStyle(src, { lang }) {
  let out = '';
  let i = 0;
  const n = src.length;
  let state = 'code'; // code | line | block | s-quot | d-quot | template | verbatim | rawstring | verbatimInterp | charInterp
  let braceDepth = 0; // interpolation holes in C# interpolated strings
  let rawQuote = null;
  const lastMeaningful = () => {
    for (let k = out.length - 1; k >= 0; k--) {
      const c = out[k];
      if (!/\s/.test(c)) return c;
    }
    return '';
  };

  while (i < n) {
    const c = src[i];
    const c2 = src.slice(i, i + 2);

    if (state === 'code') {
      if (lang === 'cs' && c === '"') {
        // C# 11 raw string literals: 3+ quotes, content copied verbatim.
        let q = 0;
        while (src[i + q] === '"') q++;
        if (q >= 3) {
          let j = i + q;
          const close = src.indexOf('"'.repeat(q), j);
          const end = close === -1 ? n : close + q;
          out += src.slice(i, end);
          i = end;
          continue;
        }
      }
      if (c2 === '//') { state = 'line'; i += 2; continue; }
      if (c2 === '/*') { state = 'block'; i += 2; continue; }
      if (lang === 'cs') {
        if ((c2 === '@$' || c2 === '$@') && src[i + 2] === '"') { state = 'verbatimInterp'; out += c2 + '"'; i += 3; continue; }
        if (c === '@' && src[i + 1] === '"') { state = 'verbatim'; out += '@"'; i += 2; continue; }
        if (c === '$' && src[i + 1] === '"') { state = 'd-quot'; out += '$"'; i += 2; continue; }
        if (c === '"') { state = 'd-quot'; i++; out += c; continue; }
        if (c === "'") { state = 's-quot'; i++; out += c; continue; }
      }
      if (lang === 'ts' || lang === 'java') {
        if (c === '"') { state = 'd-quot'; out += c; i++; continue; }
        if (c === "'") { state = 's-quot'; out += c; i++; continue; }
      }
      if (lang === 'ts' || lang === 'cs') {
        if (c === '`') { state = 'template'; i++; out += c; continue; }
      }
      if (lang === 'ts' && c === '/') {
        // Regex literal heuristic: after operators/keywords a / starts a regex,
        // after a plain identifier it is division.
        let k = out.length - 1;
        while (k >= 0 && /\s/.test(out[k])) k--;
        let isRegex;
        if (k < 0) isRegex = true;
        else if (/[A-Za-z0-9_$]/.test(out[k])) {
          let e = k;
          while (e >= 0 && /[A-Za-z0-9_$]/.test(out[e])) e--;
          const word = out.slice(e + 1, k + 1);
          isRegex = ['return', 'typeof', 'instanceof', 'in', 'of', 'new', 'delete', 'void', 'do', 'else', 'case', 'yield', 'await', 'throw'].includes(word);
        } else {
          isRegex = '=(,:[!&|?{};+-*%~^<>'.includes(out[k]);
        }
        if (isRegex) {
          let j = i + 1, inClass = false, ok = false;
          while (j < n) {
            const r = src[j];
            if (r === '\\') { j += 2; continue; }
            if (r === '[') inClass = true;
            else if (r === ']') inClass = false;
            else if (r === '/' && !inClass) { ok = true; break; }
            else if (r === '\n') break;
            j++;
          }
          if (ok) {
            out += src.slice(i, j + 1);
            i = j + 1;
            while (i < n && /[a-z]/.test(src[i])) { out += src[i]; i++; }
            continue;
          }
        }
      }
      out += c; i++; continue;
    }

    if (state === 'line') {
      if (c === '\n') { state = 'code'; out += c; }
      i++; continue;
    }

    if (state === 'block') {
      if (c2 === '*/') { state = 'code'; i += 2; out += ' '; continue; }
      if (c === '\n') out += c;
      i++; continue;
    }

    if (state === 'd-quot' || state === 's-quot') {
      const q = state === 'd-quot' ? '"' : "'";
      if (c === '\\') { out += src.slice(i, i + 2); i += 2; continue; }
      if (c === q) { state = 'code'; out += c; i++; continue; }
      if (c === '\n') { state = 'code'; out += c; i++; continue; } // unterminated, bail out
      out += c; i++; continue;
    }

    if (state === 'verbatim') {
      if (c2 === '""') { out += '""'; i += 2; continue; }
      if (c === '"') { state = 'code'; out += c; i++; continue; }
      out += c; i++; continue;
    }

    if (state === 'template') {
      if (c === '\\') { out += src.slice(i, i + 2); i += 2; continue; }
      if (c === '`') { state = 'code'; out += c; i++; continue; }
      if (c2 === '${') {
        // copy through matching brace, handling nested strings
        let depth = 1, j = i + 2;
        out += src.slice(i, j);
        while (j < n && depth > 0) {
          const r = src[j];
          if (r === '"' || r === "'" || r === '`') {
            const q = r; out += r; j++;
            while (j < n) {
              if (src[j] === '\\') { out += src.slice(j, j + 2); j += 2; continue; }
              out += src[j];
              if (src[j] === q) { j++; break; }
              j++;
            }
            continue;
          }
          if (r === '{') depth++;
          if (r === '}') { depth--; out += r; j++; continue; }
          out += r; j++;
        }
        i = j;
        continue;
      }
      out += c; i++; continue;
    }

    if (state === 'verbatimInterp') {
      if (c2 === '{{') { out += '{{'; i += 2; continue; }
      if (c === '{') {
        // hole: parse until matching } ; inside, handle normal and verbatim strings
        let depth = 1, j = i + 1;
        out += '{';
        while (j < n && depth > 0) {
          const r = src[j], r2 = src.slice(j, j + 2);
          if (r === '@' && src[j + 1] === '"') {
            out += '@"'; j += 2;
            while (j < n) {
              if (src.slice(j, j + 2) === '""') { out += '""'; j += 2; continue; }
              out += src[j];
              if (src[j] === '"') { j++; break; }
              j++;
            }
            continue;
          }
          if (r === '"' || r === "'") {
            const q = r; out += r; j++;
            while (j < n) {
              if (src[j] === '\\') { out += src.slice(j, j + 2); j += 2; continue; }
              out += src[j];
              if (src[j] === q) { j++; break; }
              j++;
            }
            continue;
          }
          if (r2 === '//') { while (j < n && src[j] !== '\n') j++; continue; }
          if (r2 === '/*') { j += 2; while (j < n && src.slice(j, j + 2) !== '*/') j++; j += 2; continue; }
          if (r === '{') depth++;
          if (r === '}') { depth--; out += r; j++; continue; }
          out += r; j++;
        }
        i = j;
        continue;
      }
      if (c2 === '""') { out += '""'; i += 2; continue; }
      if (c === '"') { state = 'code'; out += c; i++; continue; }
      out += c; i++; continue;
    }
  }
  return out;
}

function stripXmlComments(src) {
  let out = src.replace(/<!--[\s\S]*?-->/g, '');
  return collapseBlanks(out);
}

function stripCssComments(src) {
  return collapseBlanks(src.replace(/\/\*[\s\S]*?\*\//g, ''));
}

function stripSql(src) {
  let out = '';
  let i = 0;
  while (i < src.length) {
    const c2 = src.slice(i, i + 2);
    if (c2 === '--') { while (i < src.length && src[i] !== '\n') i++; continue; }
    if (c2 === '/*') { const e = src.indexOf('*/', i + 2); i = e === -1 ? src.length : e + 2; continue; }
    if (src[i] === "'") {
      let j = i + 1;
      while (j < src.length) {
        if (src[j] === "'" && src[j + 1] === "'") { j += 2; continue; }
        if (src[j] === "'") { j++; break; }
        j++;
      }
      out += src.slice(i, j); i = j; continue;
    }
    out += src[i]; i++;
  }
  return collapseBlanks(out);
}

function trimTrailingWs(text) {
  return text.split('\n').map((l) => l.replace(/[ \t]+$/, '')).join('\n');
}

const root = process.argv[2];
const exts = {
  '.cs': (s) => stripCStyle(s, { lang: 'cs' }),
  '.java': (s) => stripCStyle(s, { lang: 'java' }),
  '.ts': (s) => stripCStyle(s, { lang: 'ts' }),
  '.tsx': (s) => stripCStyle(s, { lang: 'ts' }),
  '.axaml': stripXmlComments,
  '.html': stripXmlComments,
  '.css': stripCssComments,
  '.sql': stripSql,
};

function walk(dir, acc) {
  for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
    const p = dir + '/' + e.name;
    if (e.isDirectory()) {
      if (['node_modules', 'dist', 'target', 'bin', 'obj', 'lib', '.git'].includes(e.name)) continue;
      walk(p, acc);
    } else if (exts['.' + e.name.split('.').pop().toLowerCase()]) acc.push(p);
  }
  return acc;
}

const files = walk(root, []);
for (const f of files) {
  const ext = '.' + f.split('.').pop().toLowerCase();
  const src = fs.readFileSync(f, 'utf8');
  let out;
  try { out = exts[ext](src); } catch (e) { console.error('FAIL', f, e.message); continue; }
  out = trimTrailingWs(out);
  if (out !== src) fs.writeFileSync(f, out);
}
console.log('processed', files.length, 'files');
