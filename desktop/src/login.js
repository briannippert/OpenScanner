// Start at login. Electron does this on Windows and macOS; on Linux it is an autostart file.
const { app } = require('electron');
const fs = require('node:fs');
const path = require('node:path');

function setStartAtLogin(enabled) {
  if (!app.isPackaged) return;
  if (process.platform !== 'linux') {
    app.setLoginItemSettings({ openAtLogin: enabled, args: ['--hidden'] });
    return;
  }
  const dir = path.join(app.getPath('appData'), 'autostart');
  const file = path.join(dir, 'openscanner.desktop');
  if (!enabled) {
    fs.rmSync(file, { force: true });
    return;
  }
  // An AppImage runs from a mount that changes every time; APPIMAGE is the file itself.
  const exe = (process.env.APPIMAGE || process.execPath).replace(/(["\\`$])/g, '\\$1').replace(/%/g, '%%');
  fs.mkdirSync(dir, { recursive: true });
  fs.writeFileSync(file, `[Desktop Entry]\nType=Application\nName=OpenScanner\nExec="${exe}" --hidden\nX-GNOME-Autostart-enabled=true\n`);
}

module.exports = { setStartAtLogin };
