// The tray menu, as a template for Menu.buildFromTemplate.
const { describe, activeCalls } = require('./scanner');

function trayMenu({ state, receiver, muted, hotkeys, firmware }, actions) {
  const connected = !!state?.isHardwareConnected;
  const held = state?.manualHoldFrequency != null;
  return [
    { label: describe(state), enabled: false },
    { type: 'separator' },
    { label: 'Open OpenScanner', click: actions.open },
    { label: 'Mini player', accelerator: hotkeys?.mini, registerAccelerator: false, click: actions.mini },
    { type: 'separator' },
    { label: held ? 'Resume scanning' : 'Hold', enabled: connected, accelerator: hotkeys?.hold, registerAccelerator: false, click: actions.hold },
    { label: 'Skip call', enabled: activeCalls(state).length > 0, accelerator: hotkeys?.skip, registerAccelerator: false, click: actions.skip },
    { label: 'Mute', type: 'checkbox', checked: muted, accelerator: hotkeys?.mute, registerAccelerator: false, click: actions.mute },
    ...(receiver?.zones?.length
      ? [{
        label: 'Zone',
        enabled: connected,
        submenu: receiver.zones.map((name, i) => ({ label: name, type: 'radio', checked: i === receiver.zone, click: () => actions.zone(i) })),
      }]
      : []),
    { type: 'separator' },
    ...(firmware ? [{ label: 'Radio firmware…', click: actions.firmware }] : []),
    { label: 'Desktop settings…', click: actions.settings },
    { label: 'Quit', click: actions.quit },
  ];
}

module.exports = { trayMenu };
