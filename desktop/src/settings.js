const $ = id => document.getElementById(id);
const TOGGLES = ['closeToTray', 'startAtLogin', 'autoUpdate', 'notifyTones', 'hotkeysEnabled'];
const KEYS = { hold: 'Hold', skip: 'Skip', mute: 'Mute', mini: 'Mini player' };

async function save(changes) {
  const { failedHotkeys } = await window.desktop.setSettings(changes);
  $('status').textContent = failedHotkeys.length
    ? `Not available, try other keys: ${failedHotkeys.map(k => KEYS[k]).join(', ')}` : '';
}

window.desktop.getSettings().then(({ config, channels, platform, version }) => {
  $('version').textContent = `Version ${version}`;
  if (platform === 'win32') {
    $('provider').querySelector('[value=RTL-SDR]').remove();
    $('sdrNote').remove();
  }
  $('provider').value = config.provider;
  $('provider').addEventListener('change', e => save({ provider: e.target.value }));
  for (const id of TOGGLES) {
    $(id).checked = config[id];
    $(id).addEventListener('change', e => save({ [id]: e.target.checked }));
  }
  for (const id of Object.keys(KEYS)) {
    $(`key-${id}`).value = config.hotkeys[id];
    $(`key-${id}`).addEventListener('change', e => save({ hotkeys: { [id]: e.target.value } }));
  }

  // Channels of other zones stay chosen while this zone's are listed.
  const chosen = new Set(config.notifyChannels);
  for (const { frequency, name } of channels) {
    const label = document.createElement('label');
    const text = document.createElement('span');
    text.textContent = `${name} (${frequency.toFixed(4)})`;
    const box = Object.assign(document.createElement('input'), { type: 'checkbox', checked: chosen.has(frequency) });
    box.addEventListener('change', () => {
      if (box.checked) chosen.add(frequency); else chosen.delete(frequency);
      save({ notifyChannels: [...chosen] });
    });
    label.append(text, box);
    $('channels').append(label);
  }
  if (channels.length === 0) $('channels').textContent = 'No channels yet.';
});
