// dsd-fme, which decodes P25 and DMR for an RTL-SDR. The app doesn't include it: see mbelib in THIRD-PARTY-NOTICES.md. On
// Windows it can get the build that dsd-fme's author publishes. Elsewhere there is none, and it has to be installed.
const { execFile } = require('node:child_process');
const crypto = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const { promisify } = require('node:util');

const BUILD = {
  version: '20260715',
  url: 'https://github.com/lwvmobile/dsd-fme/releases/download/20260715/dsd-fme-x86-64-cygwin-portable-20260715.zip',
  sha256: '006cfa420e79033b51ded97ed4d2d0a9715e350ffcfe35c41e89b9e6ef00e9f8',
};
const DOWNLOAD_MS = 15 * 60 * 1000;

// Windows has had a tar that reads ZIP files since 2018. Named in full, because Git's tar can't.
const unzip = (zip, dir) => promisify(execFile)(
  path.join(process.env.SystemRoot ?? 'C:\\Windows', 'System32', 'tar.exe'), ['-xf', zip, '-C', dir], { windowsHide: true });

class Decoder {
  constructor({ home, platform = process.platform, build = BUILD, extract = unzip }) {
    this.build = build;
    this.extract = extract;
    this.platform = platform;
    this.folder = path.join(home, `dsd-fme-${build.version}`);
    /** Where the downloaded programs are. They come with their own DLLs and shell, and stay together. */
    this.bin = path.join(this.folder, 'dsd-fme-portable', 'dsd-fme');
  }

  get canInstall() { return this.platform === 'win32'; }

  /** Whether the server will find a dsd-fme: the same places it looks in (PlatformTools.cs). */
  get found() {
    const dirs = [...(process.env.PATH ?? '').split(path.delimiter).filter(Boolean), this.bin];
    if (this.platform !== 'win32') dirs.push('/opt/homebrew/bin', '/usr/local/bin', '/usr/bin', '/bin');
    return dirs.some(dir => fs.existsSync(path.join(dir, this.platform === 'win32' ? 'dsd-fme.exe' : 'dsd-fme')));
  }

  /** Downloads and unpacks the build. Nothing is left behind when it fails. */
  install() {
    this.installing ??= this.#install().finally(() => { this.installing = null; });
    return this.installing;
  }

  async #install() {
    const work = `${this.folder}.part`;
    fs.rmSync(work, { recursive: true, force: true });
    fs.mkdirSync(work, { recursive: true });
    try {
      const response = await fetch(this.build.url, { signal: AbortSignal.timeout(DOWNLOAD_MS) });
      if (!response.ok) throw new Error(`The download failed (${response.status})`);
      const data = Buffer.from(await response.arrayBuffer());
      if (crypto.createHash('sha256').update(data).digest('hex') !== this.build.sha256) {
        throw new Error('The download is damaged or not the expected file');
      }
      const zip = path.join(work, 'dsd-fme.zip');
      fs.writeFileSync(zip, data);
      await this.extract(zip, work);
      fs.rmSync(zip);
      fs.rmSync(this.folder, { recursive: true, force: true });
      fs.renameSync(work, this.folder);
    } finally {
      fs.rmSync(work, { recursive: true, force: true });
    }
  }
}

module.exports = { Decoder };
