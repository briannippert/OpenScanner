// Rider can run this from a fresh checkout without a separate dependency install.
import { existsSync } from 'node:fs';
import { execFileSync } from 'node:child_process';
import path from 'node:path';

const here = import.meta.dirname;
const electron = path.join(here, 'node_modules', '.bin', process.platform === 'win32' ? 'electron.cmd' : 'electron');
if (!existsSync(electron)) {
  console.log('Installing desktop dependencies...');
  execFileSync(process.platform === 'win32' ? 'npm.cmd' : 'npm', ['ci', '--no-audit', '--no-fund'], {
    cwd: here, stdio: 'inherit', shell: process.platform === 'win32',
  });
}
