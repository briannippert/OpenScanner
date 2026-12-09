const { contextBridge, ipcRenderer } = require('electron');

contextBridge.exposeInMainWorld('desktop', {
  getSettings: () => ipcRenderer.invoke('settings:get'),
  setSettings: changes => ipcRenderer.invoke('settings:set', changes),
  installDecoder: () => ipcRenderer.invoke('decoder:install'),
  getState: () => ipcRenderer.invoke('mini:state'),
  onState: callback => ipcRenderer.on('state', (_event, state) => callback(state)),
  getFirmware: () => ipcRenderer.invoke('firmware:get'),
  onFirmware: callback => ipcRenderer.on('firmware', (_event, state) => callback(state)),
  firmware: name => ipcRenderer.send('firmware:action', name),
  action: name => ipcRenderer.send('mini:action', name),
});
