// The app's entry in a Linux desktop's menu. Wayland desktops take a window's icon from there, so without one an AppImage
// shows a generic icon.
const fs = require('node:fs');
const path = require('node:path');

/** An Exec= argument. An AppImage runs from a mount that changes every time; APPIMAGE is the file itself. */
const quoteExec = file => `"${file.replace(/(["\\`$])/g, '\\$1').replace(/%/g, '%%')}"`;

/**
 * Writes the entry, unless the AppImage was already added to the menu by another program such as AppImageLauncher.
 * name is the app's desktopName, which is also what its windows are matched by.
 */
function addLauncher({ appImage, dataHome, icon, name }) {
  const dir = path.join(dataHome, 'applications');
  const file = path.join(dir, name);
  const id = name.replace(/\.desktop$/, '');
  const others = fs.existsSync(dir) ? fs.readdirSync(dir).filter(f => f.endsWith('.desktop') && f !== name) : [];
  const taken = others.some(f => {
    try { return fs.readFileSync(path.join(dir, f), 'utf8').split('\n').includes(`StartupWMClass=${id}`); } catch { return false; }
  });
  if (taken) {
    fs.rmSync(file, { force: true });
    return;
  }
  const icons = path.join(dataHome, 'icons', 'hicolor', '256x256', 'apps');
  fs.mkdirSync(icons, { recursive: true });
  const iconFile = path.join(icons, `${id}.png`);
  fs.writeFileSync(iconFile, fs.readFileSync(icon));     // not copyFile: the source is inside app.asar
  // The icon by its path: by name, a desktop with an older icon cache in this folder doesn't find it.
  const entry = ['[Desktop Entry]', 'Type=Application', 'Name=OpenScanner', 'Comment=Radio scanner', `Exec=${quoteExec(appImage)}`,
    `TryExec=${appImage}`, `Icon=${iconFile}`, `StartupWMClass=${id}`, 'Categories=HamRadio;', ''].join('\n');
  fs.mkdirSync(dir, { recursive: true });
  if (!fs.existsSync(file) || fs.readFileSync(file, 'utf8') !== entry) fs.writeFileSync(file, entry);
}

module.exports = { addLauncher, quoteExec };
