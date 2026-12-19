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
  'p25Phase',
  'p25Slot',
  'p25Wacn',
  'p25SystemId',
  'p25Trunking',
  'p25Talkgroups',
  'ctcssHz',
];
const booleans = new Set(['avoid', 'groupAvoid', 'highPriority', 'p25Trunking']);
const numbers = new Set(['frequency', 'ctcssHz', 'lat', 'lon', 'range', 'dmrSlot', 'dmrColorCode', 'dmrTalkgroup', 'p25Phase', 'p25Slot']);
type Row = Record<string, unknown>;
/**
 * Text that a spreadsheet would run as a formula (=, +, -, @, or a leading tab/CR) is
 * exported with a leading apostrophe, which spreadsheets show as plain text. Import strips it.
 */
const FORMULA = /^[=+\-@\t\r]/;
const guardFormula = (v: unknown) => typeof v === 'string' && FORMULA.test(v) ? `'${v}` : v;
const unguardFormula = (v: string) => v.startsWith("'") && FORMULA.test(v.slice(1)) ? v.slice(1) : v;

export function writeCsv(rows: Row[]) {
  const quote = (v: unknown) => `"${String(guardFormula(v) ?? '').replaceAll('"', '""')}"`;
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
  // The BOM comes off first: left on, a quoted first header ("\uFEFF\"frequency\"") failed.
  text = text.replace(/^\uFEFF/, '');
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
    } else if (c === '"' && !cell.trim() && !closed) {
      // A quoted cell may follow spaces after the comma: a, "b"
      quoted = true;
      cell = '';
    } else if (closed && (c === ' ' || c === '\t')) continue; // spaces after a closing quote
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
  const header = lines.shift()?.map((s) => s.trim()) ?? [];
  // Spreadsheets often add empty columns at the end.
  while (header.length && !header[header.length - 1]) header.pop();
  if (
    !['frequency', 'alphaTag', 'mode'].every((h) => header.includes(h)) ||
    new Set(header).size !== header.length ||
    header.some((h) => !fields.includes(h))
  )
    throw new Error('CSV headers must include frequency, alphaTag and mode and use supported field names.');
  // Row numbers count every record after the header, blank ones included, so they match
  // what a spreadsheet shows.
  return lines
    .map((line, i) => ({ line, rowNumber: i + 2 }))
    .filter(({ line }) => line.some((cell) => cell.trim()))
    .map(({ line, rowNumber }) => {
      // Trailing empty cells (a spreadsheet's extra columns) are not extra fields.
      while (line.length > header.length && !line[line.length - 1].trim()) line = line.slice(0, -1);
      if (line.length !== header.length) throw new Error(`CSV row ${rowNumber} has the wrong number of fields.`);
      const result: Row = {};
      header.forEach((f, n) => {
        const raw = line[n];
        // Numbers and booleans ignore surrounding spaces; a blank one is omitted. Number(' ')
        // is 0, so a whitespace-only frequency used to import as 0 MHz.
        const v = numbers.has(f) || booleans.has(f) ? raw.trim() : raw;
        if (!v) return;
        if (f === 'p25Demodulation' && v.toLowerCase() === 'c4fm') result[f] = null;
        else if (numbers.has(f)) {
          const num = Number(v);
          if (!Number.isFinite(num)) throw new Error(`CSV row ${rowNumber}: invalid ${f}.`);
          result[f] = num;
        } else if (booleans.has(f)) {
          if (!['true', 'false'].includes(v.toLowerCase()))
            throw new Error(`CSV row ${rowNumber}: ${f} must be true or false.`);
          result[f] = v.toLowerCase() === 'true';
        } else result[f] = f === 'encryptionKeys' ? JSON.parse(v) : unguardFormula(v);
      });
      if (typeof result.frequency !== 'number' || result.frequency <= 0)
        throw new Error(`CSV row ${rowNumber}: frequency is required.`);
      return result;
    });
}
