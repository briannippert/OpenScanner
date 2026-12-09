// Builds bundle/: what the desktop app ships of OpenScanner, for the system this runs on.
//   node bundle.mjs [--whisper DIR] [--ffmpeg FILE] [--rtl-sdr DIR] [--flasher DIR]
// Without the first three the app uses the whisper-cli, ffmpeg and rtl-sdr programs installed on the computer, if any.
// rtl-sdr/build.sh makes the last. Without the flasher (firmware/build-flasher.sh) it can't update a DM-1701's firmware.
import { execFileSync } from 'node:child_process';
import { chmodSync, cpSync, existsSync, mkdirSync, readdirSync, rmSync } from 'node:fs';
import path from 'node:path';
import { parseArgs } from 'node:util';

const dir = { type: 'string' };
const { values } = parseArgs({ options: { whisper: dir, ffmpeg: dir, 'rtl-sdr': dir, flasher: dir } });
const here = import.meta.dirname;
const root = path.dirname(here);
const out = path.join(here, 'bundle');
const windows = process.platform === 'win32';
const rid = `${{ win32: 'win', darwin: 'osx', linux: 'linux' }[process.platform]}-${process.arch}`;
const run = (cmd, args, cwd) => execFileSync(cmd, args, { cwd, stdio: 'inherit', shell: windows });

rmSync(out, { recursive: true, force: true });
mkdirSync(path.join(out, 'bin'), { recursive: true });

const client = path.join(root, 'client');
if (!existsSync(path.join(client, 'node_modules'))) run('npm', ['ci', '--no-audit', '--no-fund'], client);
run('npm', ['run', 'build'], client);
cpSync(path.join(client, 'dist'), path.join(out, 'client', 'dist'), { recursive: true });

run('dotnet', ['publish', 'server/OpenScanner.Server', '-c', 'Release', '-r', rid, '--self-contained', 'true',
  '-p:SkipFrontendBuild=true', '-o', path.join('desktop', 'bundle', 'server')], root);

if (values.whisper) cpSync(values.whisper, path.join(out, 'whisper'), { recursive: true });
if (values.ffmpeg) {
  const target = path.join(out, 'bin', windows ? 'ffmpeg.exe' : 'ffmpeg');
  cpSync(values.ffmpeg, target);
  if (!windows) chmodSync(target, 0o755);
}
if (values['rtl-sdr']) {
  cpSync(path.join(values['rtl-sdr'], 'bin'), path.join(out, 'bin'), { recursive: true });
  cpSync(path.join(values['rtl-sdr'], 'licenses'), path.join(out, 'licenses'), { recursive: true });
}
if (values.flasher) {
  cpSync(values.flasher, path.join(out, 'bin'), { recursive: true });
  mkdirSync(path.join(out, 'firmware'));
  for (const f of readdirSync(path.join(here, 'firmware')).filter(f => f.startsWith('rfoundry-dm1701-') || f === 'licenses')) {
    cpSync(path.join(here, 'firmware', f), path.join(out, 'firmware', f), { recursive: true });
  }
}
