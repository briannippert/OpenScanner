// The desktop app's own settings, in desktop.json beside OpenScanner's data.
const fs = require('node:fs');

/** The receivers the server can run, alone or together. In this order, joined by a +, they are its Radio:Provider setting. */
const RECEIVERS = ['DM1701', 'RTL-SDR'];

const DEFAULTS = {
  /** The receivers in use, at least one. One that isn't plugged in is waited for. */
  receivers: RECEIVERS,
  port: 8091,
  closeToTray: true,
  startAtLogin: false,
  autoUpdate: true,
  muted: false,
  notifyTones: true,
  /** Frequencies (MHz) whose calls are announced. */
  notifyChannels: [],
  /** The firmware version the user said no to: not offered again. */
  firmwareDeclined: '',
  /** Writing the radio's firmware started and didn't finish. */
  firmwareUnfinished: false,
  hotkeysEnabled: true,
  hotkeys: { hold: 'Ctrl+Alt+H', skip: 'Ctrl+Alt+K', mute: 'Ctrl+Alt+M', mini: 'Ctrl+Alt+P' },
};

/** Keeps known settings of the right type and drops everything else. */
function sanitize(input, base = DEFAULTS) {
  const out = { ...base, hotkeys: { ...base.hotkeys } };
  for (const [key, value] of Object.entries(input ?? {})) {
    if (key === 'hotkeys') {
      for (const action of Object.keys(DEFAULTS.hotkeys))
        if (typeof value?.[action] === 'string') out.hotkeys[action] = value[action].trim();
    } else if (key === 'notifyChannels') {
      if (Array.isArray(value)) out.notifyChannels = value.filter(Number.isFinite);
    } else if (key === 'receivers') {
      const known = Array.isArray(value) ? RECEIVERS.filter(id => value.includes(id)) : [];
      if (known.length > 0) out.receivers = known;
    } else if (key === 'port') {
      if (Number.isInteger(value) && value > 1023 && value < 65536) out.port = value;
    } else if (key in DEFAULTS && typeof value === typeof DEFAULTS[key]) {
      out[key] = value;
    }
  }
  return out;
}

class Config {
  constructor(file) {
    this.file = file;
    let saved = {};
    try { saved = JSON.parse(fs.readFileSync(file, 'utf8')); } catch { /* first start, or damaged: defaults */ }
    this.values = sanitize(saved);
  }

  update(changes) {
    this.values = sanitize(changes, this.values);
    fs.writeFileSync(`${this.file}.tmp`, JSON.stringify(this.values, null, 2));
    fs.renameSync(`${this.file}.tmp`, this.file);
    return this.values;
  }
}

module.exports = { Config, DEFAULTS, sanitize };
