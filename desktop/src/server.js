// Runs the OpenScanner server that is bundled with the app.
const { spawn, execFile } = require('node:child_process');
const { EventEmitter } = require('node:events');
const fs = require('node:fs');
const net = require('node:net');
const path = require('node:path');

const LOOPBACK = '127.0.0.1';
// The server stops its receivers and finishes the recordings in progress (up to 15 s) first.
const STOP_TIMEOUT_MS = 20000;
/** server.log is moved to server.log.1 once it is this big. */
const LOG_LIMIT_BYTES = 5 * 1024 * 1024;

/**
 * Opens the server log for appending. It used to be truncated on every start, so after a crash
 * loop only the last run was left, though the failure message points the user to it.
 */
function openLog(file, limit = LOG_LIMIT_BYTES) {
  try {
    if (fs.statSync(file).size > limit) fs.renameSync(file, `${file}.1`);
  } catch { /* no log yet */ }
  const log = fs.createWriteStream(file, { flags: 'a' });
  log.write(`\n--- server started ${new Date().toISOString()} ---\n`);
  return log;
}

/**
 * Kills the server and everything it started (rtl_sdr, dsd-fme, ffmpeg), which would otherwise
 * keep the dongle for a while after a forced stop.
 */
function killTree(child) {
  if (process.platform === 'win32') {
    execFile('taskkill', ['/pid', String(child.pid), '/T', '/F'], () => {});
    return;
  }
  try { process.kill(-child.pid, 'SIGKILL'); }      // its own process group, see spawn()
  catch { child.kill('SIGKILL'); }
}

/** The wanted port, or any free one when another program has it. A stable port keeps the page's saved settings. */
function findPort(wanted) {
  const tryPort = port => new Promise((resolve, reject) => {
    const probe = net.createServer().once('error', reject);
    probe.listen(port, LOOPBACK, () => {
      const { port: got } = probe.address();
      probe.close(() => resolve(got));
    });
  });
  return tryPort(wanted).catch(() => tryPort(0));
}

/** Emits 'ready' (url), 'failed' (message) and 'log' (line). Restarts the server when it dies. */
class ServerProcess extends EventEmitter {
  constructor({ bundle, home, decoder }) {
    super();
    this.bundle = bundle;
    this.home = home;
    /** A folder to find dsd-fme in, after the PATH. */
    this.decoder = decoder;
    this.child = null;
    this.wanted = false;
    this.crashes = 0;
    this.starts = 0;
  }

  async start(receivers, wantedPort) {
    this.wanted = true;
    const start = ++this.starts;
    // One look at a time: a look takes the port for a moment, and another would go elsewhere.
    this.finding = Promise.resolve(this.finding).then(() => findPort(wantedPort));
    const port = await this.finding;
    if (!this.wanted || start !== this.starts) return;      // stopped, or started again, in the meantime
    this.url = `http://${LOOPBACK}:${port}`;
    const exe = path.join(this.bundle, 'server', process.platform === 'win32' ? 'OpenScanner.Server.exe' : 'OpenScanner.Server');
    fs.mkdirSync(this.home, { recursive: true });

    const child = spawn(exe, ['--urls', this.url], {
      cwd: path.dirname(exe),
      windowsHide: true,
      stdio: ['pipe', 'pipe', 'pipe'],   // closing stdin is how the server is told to stop
      // Its own process group, so a forced stop can take its children too. It still stops with
      // the app: closing stdin (also when the app dies) tells it to.
      detached: process.platform !== 'win32',
      env: {
        ...process.env,
        OPENSCANNER_HOME: this.home,
        OPENSCANNER_APP: this.bundle,
        Radio__Provider: receivers.join('+'),
        DOTNET_ENVIRONMENT: 'Production',
        ASPNETCORE_ENVIRONMENT: 'Production',
        PATH: [path.join(this.bundle, 'bin'), process.env.PATH, this.decoder].filter(Boolean).join(path.delimiter),
      },
    });
    this.child = child;
    child.stdin.on('error', () => {});
    const log = openLog(path.join(this.home, 'server.log'));
    for (const stream of [child.stdout, child.stderr]) {
      stream.on('data', data => {
        log.write(data);
        for (const line of data.toString().split('\n')) if (line.trim()) this.emit('log', line.trim());
      });
    }
    let ended = false;
    const onEnd = reason => {
      if (ended) return;
      ended = true;
      log.end();
      if (this.child === child) this.child = null;
      this.emit('exit');
      if (!this.wanted) return;
      this.crashes += 1;
      if (this.crashes > 5) {
        this.wanted = false;
        this.emit('failed', `The scanner server stopped (${reason}) and could not be restarted. See ${log.path}.`);
        return;
      }
      this.restartTimer = setTimeout(() => void this.start(receivers, port), 1000 * this.crashes);
    };
    child.once('error', error => onEnd(error.message));
    child.once('exit', (code, signal) => onEnd(signal ?? `exit code ${code}`));

    await this.#waitUntilUp(child);
  }

  async #waitUntilUp(child) {
    for (let i = 0; i < 240 && this.child === child; i++) {
      try {
        if ((await fetch(`${this.url}/api/receiver`, { signal: AbortSignal.timeout(2000) })).ok) {
          this.emit('ready', this.url);
          setTimeout(() => { if (this.child === child) this.crashes = 0; }, 60000).unref();
          return;
        }
      } catch { /* not listening yet */ }
      await new Promise(resolve => setTimeout(resolve, 250));
    }
  }

  /** Stops the server and waits for it, so it can hand the radio back. */
  async stop() {
    this.wanted = false;
    clearTimeout(this.restartTimer);
    const { child } = this;
    if (!child) return;
    await new Promise(resolve => {
      const timer = setTimeout(() => killTree(child), STOP_TIMEOUT_MS);
      this.once('exit', () => { clearTimeout(timer); resolve(); });
      child.stdin.end();
    });
  }
}

module.exports = { ServerProcess, findPort, openLog };
