const fields = [
  'frequency',
  'alphaTag',
  'description',
  'mode',
  'type',
  'tone',
  'tag',
  'license',
  'lat',
  'lon',
  'range',
  'avoid',
  'dmrSlot',
  'dmrColorCode',
  'dmrTalkgroup',
  'sdrDeviceId',
  'city',
  'state',
  'bandwidth',
  'encryptionKeys',
  'groupName',
  'groupAvoid',
  'highPriority',
  'p25Demodulation',
  'ctcssHz',
];
const numbers = new Set(['frequency', 'ctcssHz', 'lat', 'lon', 'range', 'dmrSlot', 'dmrColorCode', 'dmrTalkgroup']);
type Row = Record<string, unknown>;
export function writeCsv(rows: Row[]) {
  const quote = (v: unknown) => `"${String(v ?? '').replaceAll('"', '""')}"`;
  return [
    fields.join(','),
    ...rows.map((row) =>
      fields.map((f) => {
        // A blank CSV cell omits the setting, while JSON null explicitly selects C4FM.
        if (f === 'p25Demodulation' && row[f] === null && row.mode === 'P25') return quote('c4fm');
        return quote(f === 'encryptionKeys' && row[f] ? JSON.stringify(row[f]) : row[f]);
      }).join(','),
    ),
  ].join('\r\n');
}
export function readCsv(text: string): Row[] {
  const lines: string[][] = [];
  let row: string[] = [],
    cell = '',
    quoted = false,
    closed = false;
  for (let i = 0; i < text.length; i++) {
    const c = text[i];
    if (quoted) {
      if (c === '"' && text[i + 1] === '"') {
        cell += '"';
        i++;
      } else if (c === '"') {
        quoted = false;
        closed = true;
      } else cell += c;
    } else if (c === '"' && !cell && !closed) quoted = true;
    else if (c === ',') {
      row.push(cell);
      cell = '';
      closed = false;
    } else if (c === '\n' || c === '\r') {
      if (c === '\r' && text[i + 1] === '\n') i++;
      row.push(cell);
      lines.push(row);
      row = [];
      cell = '';
      closed = false;
    } else if (closed || c === '"') throw new Error('Invalid CSV quoting.');
    else cell += c;
  }
  if (quoted) throw new Error('Unclosed CSV quote.');
  if (cell || row.length || closed) {
    row.push(cell);
    lines.push(row);
  }
  const header = lines.shift()?.map((s) => s.replace(/^\uFEFF/, '').trim()) ?? [];
  if (
    !['frequency', 'alphaTag', 'mode'].every((h) => header.includes(h)) ||
    new Set(header).size !== header.length ||
    header.some((h) => !fields.includes(h))
  )
    throw new Error('CSV headers must include frequency, alphaTag and mode and use supported field names.');
  return lines
    .filter((line) => line.some(Boolean))
    .map((line, i) => {
      if (line.length !== header.length) throw new Error(`CSV row ${i + 2} has the wrong number of fields.`);
      const result: Row = {};
      header.forEach((f, n) => {
        const v = line[n];
        if (!v) return;
        if (f === 'p25Demodulation' && v.toLowerCase() === 'c4fm') result[f] = null;
        else if (numbers.has(f)) {
          const num = Number(v);
          if (!Number.isFinite(num)) throw new Error(`CSV row ${i + 2}: invalid ${f}.`);
          result[f] = num;
        } else if (f === 'avoid' || f === 'groupAvoid' || f === 'highPriority') {
          if (!['true', 'false'].includes(v.toLowerCase()))
            throw new Error(`CSV row ${i + 2}: ${f} must be true or false.`);
          result[f] = v.toLowerCase() === 'true';
        } else result[f] = f === 'encryptionKeys' ? JSON.parse(v) : v;
      });
      return result;
    });
}
