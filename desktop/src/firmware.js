// The DM-1701's firmware: what the radio runs, whether it has OpenScanner's changes, and installing them with
// RadioFoundry's own flashing tool. The tool leaves the bootloader, the voice codec and the channels alone.
const { spawn, execFile } = require('node:child_process');
const crypto = require('node:crypto');
const { EventEmitter } = require('node:events');
const dgram = require('node:dgram');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { frame, crc16, findSerial } = require('./radio-usb');

const VERSION = 0x02;
const UDP_PORT = 3334;
const REPLY_MS = 1500;
const RESTART_MS = 60000;
const BUSY = ['preparing', 'bootloader', 'writing', 'checking'];

/** The VERSION reply in bytes from the radio as an object, or null while it isn't complete. */
function parseVersion(bytes) {
  for (let i = 0; i + 8 <= bytes.length; i++) {
    if (bytes[i] !== 0xa5 || bytes[i + 1] !== 0x5a) continue;
    const end = i + 6 + bytes.readUInt16LE(i + 4);
    if (end + 2 > bytes.length || bytes.readUInt16LE(end) !== crc16(bytes.subarray(i + 2, end))) continue;
    if (bytes[i + 2] !== (VERSION | 0x80) || bytes[i + 6] !== 0) continue;
    const lines = bytes.toString('latin1', i + 7, end).split('\n').filter(l => l.includes('='));
    return Object.fromEntries(lines.map(l => [l.slice(0, l.indexOf('=')), l.slice(l.indexOf('=') + 1).trim()]));
  }
  return null;
}

/** The address of a radio in network mode: the computer has 13.x on the radio's adapter, and the radio 12.x. */
function networkRadio(interfaces = os.networkInterfaces()) {
  for (const a of Object.values(interfaces).flat()) {
    if (a.family === 'IPv4' && a.address.startsWith('13.') && a.mac.startsWith('02:44:')) return a.address.replace(/^13/, '12');
  }
  return null;
}

/** Sends the request with send and resolves with the radio's version, or null when it doesn't answer. */
function ask(listen, send) {
  return new Promise(resolve => {
    let got = Buffer.alloc(0);
    const timer = setTimeout(() => resolve(null), REPLY_MS);
    listen(data => {
      got = Buffer.concat([got, data]);
      const version = parseVersion(got);
      if (version) { clearTimeout(timer); resolve(version); }
    });
    send(frame(VERSION));
  });
}

async function askUdp(address) {
  const socket = dgram.createSocket('udp4');
  socket.on('error', () => {});
  try {
    return await ask(cb => socket.on('message', (data, from) => { if (from.address === address) cb(data); }),
      request => socket.send(request, UDP_PORT, address, () => {}));
  } finally { socket.close(); }
}

async function askSerial(name) {
  const { SerialPort } = require('serialport');
  const port = new SerialPort({ path: name, baudRate: 115200, autoOpen: false });
  port.on('error', () => {});
  await new Promise((resolve, reject) => port.open(e => (e ? reject(e) : resolve())));
  try { return await ask(cb => port.on('data', cb), request => port.write(request)); }
  finally { await new Promise(resolve => port.close(() => resolve())); }
}

/** The connected radio as { port, version }, or null. */
async function readRadio() {
  const serial = await findSerial();
  if (serial) {
    const version = await askSerial(serial);
    return version && { port: serial, version };
  }
  const address = networkRadio();
  const version = address && await askUdp(address);
  return version ? { port: `udp:${address}`, version } : null;
}

const patchNumber = text => Number(/^openscanner-(\d+)$/.exec(text ?? '')?.[1] ?? 0);

/**
 * 'current': has our changes. 'update': can be given them. 'other': not a DM-1701. 'newer': its RadioFoundry is newer
 * than ours, or its age isn't known, and installing ours could put it back to an older version.
 */
function classify(version, manifest) {
  if (version.board !== 'DM-1701') return 'other';
  if (patchNumber(version.patch) >= patchNumber(manifest.version)) return 'current';
  if (patchNumber(version.patch) > 0 || version.git?.split('-')[0] === manifest.git) return 'update';
  const time = Number(version.git_time);
  return time > 0 && time <= manifest.git_time ? 'update' : 'newer';
}

/**
 * Why the image can't be flashed, or null when it matches its manifest. A damaged or replaced
 * file would otherwise be written to the radio as it is, which can leave it unable to start.
 */
function imageProblem(file, image) {
  if (!image?.sha256 || !image?.size) return 'The firmware manifest has no checksum.';
  let bytes;
  try { bytes = fs.readFileSync(file); } catch { return 'The firmware image is missing.'; }
  if (bytes.length !== image.size) return 'The firmware image is damaged (wrong size). Reinstall OpenScanner.';
  const sha256 = crypto.createHash('sha256').update(bytes).digest('hex');
  return sha256 === image.sha256.toLowerCase() ? null : 'The firmware image is damaged (checksum mismatch). Reinstall OpenScanner.';
}

/** What a line of the flashing tool's output says about its progress, or null. */
function progress(line) {
  if (/^Put the .* in its bootloader/.test(line)) return { phase: 'bootloader' };
  if (/^\s*erase sector/.test(line)) return { phase: 'writing', percent: 0 };
  const percent = /^writing .*\((\d+)%\)/.exec(line);
  return percent ? { phase: 'writing', percent: Number(percent[1]) } : null;
}

/** Emits 'change' with its state: { phase, percent, message, radio, target, log }. */
class Firmware extends EventEmitter {
  /** unfinished: { get, set } for whether an install was started and not finished, which survives a restart. */
  constructor({ bundle, unfinished, read = readRadio, restartMs = RESTART_MS }) {
    super();
    Object.assign(this, { unfinished, read, restartMs });
    this.tool = path.join(bundle, 'bin', process.platform === 'win32' ? 'rfoundry.exe' : 'rfoundry');
    const dir = path.join(bundle, 'firmware');
    const file = fs.existsSync(dir) && fs.readdirSync(dir).find(f => /^rfoundry-dm1701-.*\.json$/.test(f));
    this.available = !!file && fs.existsSync(this.tool);
    if (this.available) {
      this.manifest = JSON.parse(fs.readFileSync(path.join(dir, file), 'utf8'));
      this.image = path.join(dir, this.manifest.image.file);
    }
    this.state = { phase: 'none', target: this.manifest?.version };
  }

  get busy() { return BUSY.includes(this.state.phase); }

  #set(changes) {
    this.state = { ...this.state, ...changes };
    this.emit('change', this.state);
  }

  /** Asks the radio what it runs. Returns the phase. */
  async check() {
    if (!this.available || this.busy) return this.state.phase;
    const found = await this.read().catch(() => null);
    if (this.busy) return this.state.phase;
    this.port = found?.port;
    if (found?.version.board === 'DM-1701' && this.unfinished.get()) this.unfinished.set(false);   // it starts, so nothing is half written
    const phase = found ? classify(found.version, this.manifest) : this.unfinished.get() ? 'unfinished' : 'none';
    this.#set({ phase, message: '', radio: found && { board: found.version.board, git: found.version.git, patch: found.version.patch } });
    return phase;
  }

  /** Installs the firmware. The scanner must have let go of the radio. */
  async install() {
    if (!['update', 'unfinished'].includes(this.state.phase)) return;
    const problem = imageProblem(this.image, this.manifest.image);
    if (problem) { this.#set({ phase: 'failed', message: problem }); return; }
    const retry = this.state.phase === 'unfinished';
    const port = retry ? [] : ['--port', this.port];
    this.cancelled = false;
    this.#set({ phase: 'preparing', percent: 0, message: '', log: '' });
    // The bootloader's key comes from the running radio. Saved first, an install that stops halfway can be run again.
    let code = retry ? 0 : await this.#run(['key', '--board', 'dm1701', '--save', ...port]);
    if (code === 0 && !this.cancelled) {
      code = await this.#run(['flash', this.image, '--board', 'dm1701', '--yes', '--no-reporting', '--no-verify', '--wait', '600', ...port]);
    }
    if (this.cancelled) { this.#set({ phase: 'none' }); await this.check(); return; }
    if (code !== 0) {
      const error = /^error: (.*)/m.exec(this.state.log)?.[1] ?? `The flashing tool stopped (${code}).`;
      this.#set({ phase: 'failed', message: error });
      return;
    }
    this.#set({ phase: 'checking' });
    const until = Date.now() + this.restartMs;
    let found = null;
    while (!found && Date.now() < until) {
      await new Promise(resolve => setTimeout(resolve, Math.min(1000, this.restartMs / 10)));
      found = await this.read().catch(() => null);
    }
    if (found && classify(found.version, this.manifest) === 'current') {
      this.unfinished.set(false);
      this.#set({ phase: 'done', radio: { board: found.version.board, git: found.version.git, patch: found.version.patch } });
    } else {
      this.#set({ phase: 'failed', message: found ? 'The radio started, but still reports its old firmware.'
        : 'The firmware was written, but the radio hasn\'t answered. Switch it off and on normally, then check again.' });
    }
  }

  /** Stops an install that hasn't written anything yet. */
  cancel() {
    if (!['preparing', 'bootloader'].includes(this.state.phase) || !this.child) return;
    this.cancelled = true;
    // The tool is a program inside a program: on Windows ending the outer one would leave the inner one waiting.
    if (process.platform === 'win32') execFile('taskkill', ['/pid', String(this.child.pid), '/T', '/F'], () => {});
    else this.child.kill('SIGTERM');
  }

  #run(args) {
    return new Promise(resolve => {
      const child = spawn(this.tool, args, { windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'], env: { ...process.env, REPORTING: '0' } });
      this.child = child;
      let rest = '';
      const onData = data => {
        const lines = (rest + data).split('\n');
        rest = lines.pop();
        for (const line of lines) {
          const step = progress(line);
          if (step?.phase === 'writing' && !this.unfinished.get()) this.unfinished.set(true);
          this.#set({ ...step, log: `${this.state.log}${line}\n` });
        }
      };
      child.stdout.on('data', onData);
      child.stderr.on('data', onData);
      child.once('error', error => { this.child = null; this.#set({ log: `${this.state.log}error: ${error.message}\n` }); resolve(-1); });
      child.once('close', code => { this.child = null; if (rest) onData('\n'); resolve(code ?? -1); });
    });
  }
}

module.exports = {
  imageProblem, Firmware, classify, networkRadio, parseVersion, progress };
