const TONES: Record<string, string> = {
  apk: 'orange',
  pdf: 'red',
  doc: 'blue',
  docx: 'blue',
  rtf: 'blue',
  xls: 'green',
  xlsx: 'green',
  csv: 'green',
  ppt: 'amber',
  pptx: 'amber',
  zip: 'violet',
  '7z': 'violet',
  rar: 'violet',
  tar: 'violet',
  gz: 'violet',
  mp3: 'teal',
  ogg: 'teal',
  wav: 'teal',
  m4a: 'teal',
  flac: 'teal',
  txt: 'slate',
  json: 'slate',
  xml: 'slate',
  yaml: 'slate',
  yml: 'slate',
  exe: 'indigo',
  msi: 'indigo',
};

export function FileBadge({ fileName }: { fileName: string }) {
  const dot = fileName.lastIndexOf('.');
  const extension = dot >= 0 && dot < fileName.length - 1
    ? fileName.slice(dot + 1).toLowerCase()
    : 'file';
  const label = extension.slice(0, 4).toUpperCase();
  return <span className={`file-badge file-badge-${TONES[extension] || 'accent'}`}>{label}</span>;
}
