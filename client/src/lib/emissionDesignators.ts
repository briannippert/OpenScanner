const modulation: Record<string, string> = {
  A: 'AM', F: 'FM', G: 'Phase modulation', J: 'Single sideband',
  D: 'Amplitude and angle modulation',
};

const content: Record<string, string> = {
  A: 'Morse code', B: 'Telegraphy', C: 'Fax', D: 'Data',
  E: 'Voice', F: 'Video', N: 'Unmodulated carrier', W: 'Combined signals',
};

export function describeEmission(raw: string): string {
  const code = raw.trim().toUpperCase();
  const match = /^(\d*)([HKMG])(\d*)([A-Z])([0-9X])([A-Z])(?:[A-Z0-9]{0,2})$/.exec(code);
  if (!match || (!match[1] && !match[3])) return `Unknown emission (${raw})`;

  const [, whole, unit, fraction, carrier, signal, information] = match;
  const units = { H: 'Hz', K: 'kHz', M: 'MHz', G: 'GHz' };
  const bandwidth = `${Number(`${whole || '0'}.${fraction || '0'}`)} ${units[unit as keyof typeof units]}`;
  const type = content[information] ?? 'Unspecified content';
  let description = [modulation[carrier], type.toLowerCase()].filter(Boolean).join(' ');
  if (signal === '3' && (carrier === 'F' || carrier === 'G') && information === 'E') {
    description = carrier === 'F' ? 'Analog FM voice' : 'Analog phase-modulated voice';
  } else if (/^8K10F1[EDW]/.test(code)) {
    description = `P25 ${type.toLowerCase()}`;
  } else if (/^7K60F[X7][EDW]/.test(code)) {
    description = `DMR ${type.toLowerCase()}`;
  }
  return `${description} · ${bandwidth} (${raw})`;
}
