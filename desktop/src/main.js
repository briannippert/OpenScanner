const {
  app, BrowserWindow, Menu, Notification, Tray, dialog, globalShortcut, ipcMain, nativeImage, powerSaveBlocker, shell,
} = require('electron');
const path = require('node:path');
const { Config } = require('./config');
const { ServerProcess } = require('./server');
const { Scanner, activeCalls, describe } = require('./scanner');
const { Announcer } = require('./notify');
const { setStartAtLogin } = require('./login');
const { findSerial, switchToNetwork } = require('./radio-usb');
const { Firmware, networkRadio } = require('./firmware');
const { trayMenu } = require('./menu');

const RADIO_POLL_MS = 5000;
const UPDATE_POLL_MS = 6 * 60 * 60 * 1000;
const LOCAL_PAGES = { preload: path.join(__dirname, 'preload.js'), contextIsolation: true, sandbox: true };
const ICON = path.join(__dirname, 'assets', 'icon.png');

// On Wayland global shortcuts go through the desktop's own portal, which asks the user once.
if (process.platform === 'linux') app.commandLine.appendSwitch('enable-features', 'GlobalShortcutsPortal');
app.setAppUserModelId('io.github.briannippert.openscanner');

let config, server, firmware, tray, mainWindow, miniWindow, settingsWindow, firmwareWindow, routeWarned;
let quitting = false;
const scanner = new Scanner();
const announcer = new Announcer();

if (!app.requestSingleInstanceLock()) app.quit();
else {
  app.on('second-instance', showMain);
  app.whenReady().then(start);
}

async function start() {
  const home = app.getPath('userData');
  config = new Config(path.join(home, 'desktop.json'));
  const bundle = app.isPackaged ? path.join(process.resourcesPath, 'openscanner') : path.join(__dirname, '..', 'bundle');
  server = new ServerProcess({ bundle, home });
  firmware = new Firmware({
    bundle,
    unfinished: { get: () => config.values.firmwareUnfinished, set: value => config.update({ firmwareUnfinished: value }) },
  });
  firmware.on('change', state => firmwareWindow?.webContents.send('firmware', state));
  server.on('ready', url => {
    scanner.connect(url);
    void mainWindow.loadURL(url);
  });
  server.on('failed', message => dialog.showErrorBox('OpenScanner', message));
  server.on('log', line => {
    if (routeWarned || !line.includes('internet traffic for 13.x')) return;
    routeWarned = true;
    showMain();
    void dialog.showMessageBox(mainWindow, {
      type: 'warning', message: 'The radio has taken over part of your internet traffic',
      detail: 'OpenScanner won\'t use the radio until this is fixed, because that traffic could go out over the air. '
        + (firmware.available ? 'Choose "Radio firmware…" in the Scanner menu to fix it in the radio.'
          : 'Unplug the radio and see "The radio\'s network routes" in the DM-1701 guide.'),
    });
  });

  createMain(!process.argv.includes('--hidden'));
  createTray();
  registerHotkeys();
  scanner.on('state', refresh);
  scanner.on('call', call => notify(announcer.forCall(call, config.values)));
  scanner.on('event', event => notify(announcer.forEvent(event, config.values)));

  setInterval(findRadio, RADIO_POLL_MS);
  void findRadio();
  startUpdates();
  await server.start(config.values.provider, config.values.port);
}

// ---------------------------------------------------------------- windows

function createMain(show) {
  mainWindow = new BrowserWindow({
    width: 1440, height: 900, minWidth: 420, minHeight: 500, show, icon: ICON, backgroundColor: '#08090b', title: 'OpenScanner',
    // The page plays the live audio, so it keeps running while its window is closed to the tray.
    webPreferences: { contextIsolation: true, sandbox: true, backgroundThrottling: false },
  });
  mainWindow.webContents.setUserAgent(`${mainWindow.webContents.getUserAgent()} OpenScannerDesktop/${app.getVersion()}`);
  mainWindow.webContents.setAudioMuted(config.values.muted);
  // The page starts its audio on the first click, as browsers require. Here nobody should have to click.
  mainWindow.webContents.on('did-finish-load', () => {
    void mainWindow.webContents.executeJavaScript('setTimeout(() => window.dispatchEvent(new Event("click")), 500); 0', true);
  });
  keepLocal(mainWindow.webContents);
  mainWindow.on('close', event => {
    if (quitting) return;
    event.preventDefault();
    if (config.values.closeToTray) mainWindow.hide();
    else app.quit();
  });
  void mainWindow.loadFile(path.join(__dirname, 'loading.html'));
}

/** Only the scanner's own pages open in the app; links to anywhere else go to the browser. */
function keepLocal(contents) {
  const isOurs = url => !!server.url && new URL(url).origin === server.url;
  const external = url => { if (/^https?:/.test(url)) void shell.openExternal(url); };
  contents.setWindowOpenHandler(({ url }) => {
    if (isOurs(url)) return { action: 'allow', overrideBrowserWindowOptions: { icon: ICON, autoHideMenuBar: true } };
    external(url);
    return { action: 'deny' };
  });
  contents.on('did-create-window', window => keepLocal(window.webContents));
  contents.on('will-navigate', (event, url) => {
    if (isOurs(url)) return;
    event.preventDefault();
    external(url);
  });
}

function showMain() {
  if (!mainWindow || quitting) return;
  if (mainWindow.isMinimized()) mainWindow.restore();
  mainWindow.show();
  mainWindow.focus();
}

function toggleMini() {
  if (miniWindow) { miniWindow.close(); return; }
  miniWindow = new BrowserWindow({
    width: 340, height: 104, resizable: false, frame: false, alwaysOnTop: true, skipTaskbar: true, fullscreenable: false,
    icon: ICON, title: 'OpenScanner mini player', backgroundColor: '#111317', webPreferences: LOCAL_PAGES,
  });
  miniWindow.setAlwaysOnTop(true, 'floating');
  miniWindow.on('closed', () => { miniWindow = null; });
  void miniWindow.loadFile(path.join(__dirname, 'mini.html'));
}

function showSettings() {
  if (settingsWindow) { settingsWindow.focus(); return; }
  settingsWindow = new BrowserWindow({
    width: 560, height: 720, icon: ICON, title: 'Desktop settings', backgroundColor: '#111317', autoHideMenuBar: true,
    webPreferences: LOCAL_PAGES,
  });
  settingsWindow.on('closed', () => { settingsWindow = null; });
  void settingsWindow.loadFile(path.join(__dirname, 'settings.html'));
}

function showFirmware() {
  if (firmwareWindow) { firmwareWindow.focus(); return; }
  firmwareWindow = new BrowserWindow({
    width: 560, height: 560, icon: ICON, title: 'Radio firmware', backgroundColor: '#111317', autoHideMenuBar: true,
    webPreferences: LOCAL_PAGES,
  });
  firmwareWindow.on('close', event => { if (updating) event.preventDefault(); });
  firmwareWindow.on('closed', () => { firmwareWindow = null; });
  void firmwareWindow.loadFile(path.join(__dirname, 'firmware.html'));
  void firmware.check();
}

// ---------------------------------------------------------------- tray, hotkeys, notifications

const actions = {
  open: showMain,
  mini: toggleMini,
  settings: showSettings,
  firmware: showFirmware,
  quit: () => app.quit(),
  hold: () => attempt(scanner.toggleHold()),
  skip: () => attempt(scanner.skip()),
  zone: index => attempt(scanner.setZone(index)),
  mute: () => {
    config.update({ muted: !config.values.muted });
    mainWindow.webContents.setAudioMuted(config.values.muted);
    refresh();
  },
};

const attempt = promise => promise.catch(error => console.error(error.message));

function createTray() {
  const image = nativeImage.createFromPath(path.join(__dirname, 'assets', 'tray.png'));
  tray = new Tray(process.platform === 'darwin' ? image.resize({ width: 18 }) : image);
  tray.on('click', () => { if (process.platform !== 'darwin') showMain(); });
  Menu.setApplicationMenu(Menu.buildFromTemplate([
    ...(process.platform === 'darwin' ? [{ role: 'appMenu' }] : []),
    { label: 'Scanner', submenu: [
      { label: 'Mini player', click: actions.mini },
      ...(firmware.available ? [{ label: 'Radio firmware…', click: actions.firmware }] : []),
      { label: 'Desktop settings…', click: actions.settings },
      { type: 'separator' },
      { label: 'Quit', accelerator: 'CmdOrCtrl+Q', click: actions.quit },
    ] },
    { role: 'editMenu' }, { role: 'viewMenu' },
  ]));
  refresh();
}

let shownMenu = '';
function miniState() {
  const { state } = scanner;
  return {
    text: describe(state),
    active: activeCalls(state).length > 0,
    held: state?.manualHoldFrequency != null,
    connected: !!state?.isHardwareConnected,
    muted: config.values.muted,
    frequency: activeCalls(state)[0]?.frequency ?? null,
    source: state?.sourceID ?? null,
  };
}

function refresh() {
  const info = miniState();
  miniWindow?.webContents.send('state', info);
  // State comes several times a second. Replacing the menu closes it on some desktops, so only when it would differ.
  const { zones, zone } = scanner.receiver;
  const hotkeys = config.values.hotkeysEnabled ? config.values.hotkeys : undefined;
  const key = JSON.stringify([info.text, info.active, info.held, info.connected, info.muted, zones, zone, hotkeys]);
  if (!tray || key === shownMenu) return;
  shownMenu = key;
  tray.setToolTip(`OpenScanner: ${info.text}`);
  tray.setContextMenu(Menu.buildFromTemplate(
    trayMenu({ state: scanner.state, receiver: scanner.receiver, muted: info.muted, hotkeys, firmware: firmware.available }, actions)));
}

/** Returns the hotkeys that could not be registered: malformed, or taken by another program. */
function registerHotkeys() {
  globalShortcut.unregisterAll();
  if (!config.values.hotkeysEnabled) return [];
  return Object.entries(config.values.hotkeys).filter(([action, keys]) => {
    if (!keys) return false;
    try { return !globalShortcut.register(keys, actions[action]); } catch { return true; }
  }).map(([action]) => action);
}

function notify(message, onClick = showMain) {
  if (!message || !Notification.isSupported()) return;
  const notification = new Notification({ ...message, icon: ICON });
  notification.on('click', onClick);
  notification.show();
}

// ---------------------------------------------------------------- radio and updates

let looking = false;
let updating = false;
let firmwareChecked = false;
async function findRadio() {
  if (looking || updating || quitting || config.values.provider !== 'DM1701') return;
  if (firmwareWindow && firmware.state.phase === 'failed') return;     // let its message be read
  looking = true;
  try {
    const serial = scanner.state?.isHardwareConnected ? undefined : await findSerial();
    if (!serial && !networkRadio()) { firmwareChecked = false; return; }
    if (!firmwareChecked || serial) {
      const phase = await firmware.check();
      firmwareChecked = phase !== 'none';
      if (phase === 'update') offerFirmware();
      // In network mode, firmware without our changes takes over internet addresses. Only Linux can be set up to stop it.
      if (phase === 'update' && process.platform !== 'linux') return;
    }
    if (!serial || updating) return;
    await switchToNetwork(serial);
    console.log('Switched the radio to USB network mode');
  } catch (error) {
    console.error(`Could not switch the radio to network mode: ${error.message}`);
  } finally {
    looking = false;
  }
}

let offered = false;
function offerFirmware() {
  if (offered || config.values.firmwareDeclined === firmware.manifest.version) return;
  offered = true;
  if (mainWindow.isVisible()) showFirmware();
  else notify({ title: 'Radio firmware', body: 'Your DM-1701 can get OpenScanner\'s firmware changes.' }, showFirmware);
}

async function updateFirmware() {
  if (updating) return;
  updating = true;
  const awake = powerSaveBlocker.start('prevent-app-suspension');
  try {
    scanner.close();
    scanner.state = null;
    await server.stop();      // lets go of the radio
    // The radio may be changing its USB mode just now: give it time to come back.
    for (let i = 0; i < 15 && await firmware.check() === 'none'; i++) await new Promise(resolve => setTimeout(resolve, 1000));
    await firmware.install();
  } catch (error) {
    console.error(`Firmware: ${error.message}`);
  } finally {
    powerSaveBlocker.stop(awake);
    updating = false;
    void mainWindow.loadFile(path.join(__dirname, 'loading.html'));
    void server.start(config.values.provider, config.values.port);
  }
}

function startUpdates() {
  if (!app.isPackaged) return;
  const { autoUpdater } = require('electron-updater');
  // macOS only installs updates that are signed, and this app isn't: there it says where to get one.
  const canInstall = process.platform !== 'darwin';
  autoUpdater.autoDownload = canInstall;
  autoUpdater.on('error', error => console.error(`Update check: ${error.message}`));
  autoUpdater.on('update-available', info => {
    if (!canInstall) notify({ title: 'OpenScanner update', body: `Version ${info.version} is on the GitHub releases page.` });
  });
  autoUpdater.on('update-downloaded', info =>
    notify({ title: 'OpenScanner update', body: `Version ${info.version} will be installed when you quit.` }));
  const check = () => { if (config.values.autoUpdate) autoUpdater.checkForUpdates()?.catch(() => {}); };
  setTimeout(check, 15000);
  setInterval(check, UPDATE_POLL_MS);
}

// ---------------------------------------------------------------- settings and mini player pages

const fromOurPage = event => event.senderFrame?.url.startsWith('file:');

ipcMain.handle('settings:get', async event => {
  if (!fromOurPage(event)) return null;
  const channels = await scanner.api('GET', 'channels').catch(() => []);
  return { config: config.values, channels: channels.map(c => ({ frequency: c.frequency, name: c.alphaTag })), platform: process.platform, version: app.getVersion() };
});

ipcMain.handle('settings:set', async (event, changes) => {
  if (!fromOurPage(event)) return null;
  if (updating) return { config: config.values, failedHotkeys: [] };
  const { provider } = config.values;
  const values = config.update(changes);
  setStartAtLogin(values.startAtLogin);
  const failed = registerHotkeys();
  refresh();
  if (values.provider !== provider) {
    scanner.close();
    scanner.state = null;
    await server.stop();
    void mainWindow.loadFile(path.join(__dirname, 'loading.html'));
    void server.start(values.provider, values.port);
  }
  return { config: values, failedHotkeys: failed };
});

ipcMain.handle('mini:state', event => (fromOurPage(event) ? miniState() : null));
ipcMain.on('mini:action', (event, action) => {
  if (fromOurPage(event) && ['hold', 'skip', 'mute', 'mini', 'open'].includes(action)) actions[action]();
});

ipcMain.handle('firmware:get', event => (fromOurPage(event) ? firmware.state : null));
ipcMain.on('firmware:action', (event, action) => {
  if (!fromOurPage(event)) return;
  if (action === 'install') void updateFirmware();
  else if (action === 'cancel') firmware.cancel();
  else if (action === 'check' && !updating) void firmware.check();
  else if (action === 'decline' && !updating) {
    config.update({ firmwareDeclined: firmware.manifest.version });
    firmwareWindow?.close();
  }
});

// ---------------------------------------------------------------- end

app.on('activate', showMain);
app.on('window-all-closed', () => {});
app.on('before-quit', event => {
  if (quitting) return;
  if (updating) {     // a radio whose firmware is half written doesn't start
    event.preventDefault();
    showFirmware();
    return;
  }
  quitting = true;
  // The server hands the radio back (its transmit block off) before the app goes away.
  event.preventDefault();
  globalShortcut.unregisterAll();
  scanner.close();
  mainWindow?.destroy();
  Promise.resolve(server?.stop()).finally(() => app.quit());
});
for (const signal of ['SIGINT', 'SIGTERM']) process.on(signal, () => app.quit());
