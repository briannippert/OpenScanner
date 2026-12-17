const {
  app, BrowserWindow, Menu, Notification, Tray, dialog, globalShortcut, ipcMain, nativeImage, powerSaveBlocker, session, shell,
} = require('electron');
const path = require('node:path');
const { Config } = require('./config');
const { ServerProcess } = require('./server');
const { Scanner, activeCalls, describe, radioConnected } = require('./scanner');
const { Announcer } = require('./notify');
const { setStartAtLogin } = require('./login');
const { findSerial, switchToNetwork } = require('./radio-usb');
const { Firmware, networkRadio } = require('./firmware');
const { trayMenu } = require('./menu');
const { Decoder } = require('./dsd');
const { addLauncher } = require('./launcher');

const RADIO_POLL_MS = 5000;
const UPDATE_POLL_MS = 6 * 60 * 60 * 1000;
const LOCAL_PAGES = { preload: path.join(__dirname, 'preload.js'), contextIsolation: true, sandbox: true };
const ICON = path.join(__dirname, 'assets', 'icon.png');
const page = name => path.join(__dirname, 'pages', `${name}.html`);

// On Wayland global shortcuts go through the desktop's own portal, which asks the user once.
if (process.platform === 'linux') app.commandLine.appendSwitch('enable-features', 'GlobalShortcutsPortal');
app.setAppUserModelId('io.github.briannippert.openscanner');

let config, server, decoder, firmware, tray, mainWindow, miniWindow, settingsWindow, firmwareWindow, routeWarned;
let quitting = false;
const scanner = new Scanner();
const announcer = new Announcer();

if (!app.requestSingleInstanceLock()) app.quit();
else {
  app.on('second-instance', showMain);
  app.whenReady().then(start);
}

/**
 * The page's own permissions: keeping the screen awake while scanning, and full screen.
 * Electron grants every request by default (camera, microphone, location...), so anything
 * else is refused.
 */
const PERMISSIONS = new Set(['screen-wake-lock', 'fullscreen']);
function limitPermissions() {
  session.defaultSession.setPermissionRequestHandler((_contents, permission, callback) => callback(PERMISSIONS.has(permission)));
  session.defaultSession.setPermissionCheckHandler((_contents, permission) => PERMISSIONS.has(permission));
}

async function start() {
  limitPermissions();
  const home = app.getPath('userData');
  config = new Config(path.join(home, 'desktop.json'));
  const bundle = app.isPackaged ? path.join(process.resourcesPath, 'openscanner') : path.join(__dirname, '..', 'bundle');
  decoder = new Decoder({ home });
  server = new ServerProcess({ bundle, home, decoder: decoder.bin });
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

  if (app.isPackaged && process.env.APPIMAGE) {
    const dataHome = process.env.XDG_DATA_HOME || path.join(app.getPath('home'), '.local', 'share');
    try {
      addLauncher({ appImage: process.env.APPIMAGE, dataHome, icon: ICON, name: require('../package.json').desktopName });
    } catch (error) { console.error(`Could not add the app to the menu: ${error.message}`); }
  }
  createMain(!process.argv.includes('--hidden'));
  createTray();
  registerHotkeys();
  scanner.on('state', refresh);
  scanner.on('call', call => notify(announcer.forCall(call, config.values)));
  scanner.on('event', event => notify(announcer.forEvent(event, config.values)));

  setInterval(findRadio, RADIO_POLL_MS);
  void findRadio();
  startUpdates();
  startServer();
}

// ---------------------------------------------------------------- server

function startServer() {
  void mainWindow.loadFile(page('loading'));
  void server.start(config.values.receivers, config.values.port);
}

/** Stops the server and waits for it, so it lets go of the radio. An open page would hold that up. */
async function stopServer() {
  scanner.close();
  scanner.state = null;
  void mainWindow.loadFile(page('loading'));
  await server.stop();
}

let restarting = Promise.resolve();
/** Restarts the server with the current settings. One restart at a time. */
function restartServer() {
  restarting = restarting.then(async () => {
    if (quitting) return;
    await stopServer();
    if (!quitting) startServer();
  }).catch(error => console.error(error));
  return restarting;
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
  void miniWindow.loadFile(page('mini'));
}

function showSettings() {
  if (settingsWindow) { settingsWindow.focus(); return; }
  settingsWindow = new BrowserWindow({
    width: 560, height: 720, icon: ICON, title: 'Desktop settings', backgroundColor: '#111317', autoHideMenuBar: true,
    webPreferences: LOCAL_PAGES,
  });
  settingsWindow.on('closed', () => { settingsWindow = null; });
  void settingsWindow.loadFile(page('settings'));
}

function showFirmware() {
  if (firmwareWindow) { firmwareWindow.focus(); return; }
  firmwareWindow = new BrowserWindow({
    width: 560, height: 560, icon: ICON, title: 'Radio firmware', backgroundColor: '#111317', autoHideMenuBar: true,
    webPreferences: LOCAL_PAGES,
  });
  firmwareWindow.on('close', event => { if (updating) event.preventDefault(); });
  firmwareWindow.on('closed', () => { firmwareWindow = null; });
  void firmwareWindow.loadFile(page('firmware'));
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
  const calls = activeCalls(state);
  return {
    text: describe(state),
    active: calls.length > 0,
    held: state?.manualHoldFrequency != null,
    connected: !!state?.isHardwareConnected,
    muted: config.values.muted,
    frequency: calls[0]?.frequency ?? null,
    source: calls.length > 1 ? null : state?.sourceID ?? null,      // whose it is isn't known with several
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
  if (looking || updating || quitting || !config.values.receivers.includes('DM1701')) return;
  if (firmwareWindow && firmware.state.phase === 'failed') return;     // let its message be read
  looking = true;
  try {
    const serial = radioConnected(scanner.state) ? undefined : await findSerial();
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
    // A radio check already past its `updating` test would talk to the serial port alongside
    // the install's own checks; one of them failed and the install silently did nothing.
    while (looking) await new Promise(resolve => setTimeout(resolve, 100));
    await restarting;
    await stopServer();
    // The radio may be changing its USB mode just now: give it time to come back.
    for (let i = 0; i < 15 && await firmware.check() === 'none'; i++) await new Promise(resolve => setTimeout(resolve, 1000));
    await firmware.install();
  } catch (error) {
    console.error(`Firmware: ${error.message}`);
  } finally {
    powerSaveBlocker.stop(awake);
    updating = false;
    if (!quitting) startServer();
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
  return {
    config: config.values, channels: channels.map(c => ({ frequency: c.frequency, name: c.alphaTag })),
    decoder: { found: decoder.found, canInstall: decoder.canInstall }, platform: process.platform, version: app.getVersion(),
  };
});

ipcMain.handle('decoder:install', async event => {
  if (!fromOurPage(event) || !decoder.canInstall) return null;
  try {
    await decoder.install();
  } catch (error) {
    return { error: error.message };
  }
  if (!updating) await restartServer();     // it looks for its tools once
  return {};
});

ipcMain.handle('settings:set', async (event, changes) => {
  if (!fromOurPage(event)) return null;
  if (updating) return { config: config.values, failedHotkeys: [] };
  const before = config.values.receivers.join();
  const values = config.update(changes);
  setStartAtLogin(values.startAtLogin);
  const failed = registerHotkeys();
  refresh();
  if (values.receivers.join() !== before) await restartServer();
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
