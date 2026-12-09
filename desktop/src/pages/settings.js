const $ = id => document.getElementById(id);
const TOGGLES = ['closeToTray', 'startAtLogin', 'autoUpdate', 'notifyTones', 'hotkeysEnabled'];
const RECEIVERS = ['DM1701', 'RTL-SDR'];
const KEYS = { hold: 'Hold', skip: 'Skip', mute: 'Mute', mini: 'Mini player' };

async function save(changes) {
  const { failedHotkeys } = await window.desktop.setSettings(changes);
  $('status').textContent = failedHotkeys.length
    ? `Not available, try other keys: ${failedHotkeys.map(k => KEYS[k]).join(', ')}` : '';
}

const DRIVER = {
  win32: 'Windows needs the WinUSB driver for the dongle. Set it once with Zadig (zadig.akeo.ie), for "Bulk-In, Interface (Interface 0)".',
  linux: 'If the dongle isn\'t found, install your system\'s rtl-sdr package: it allows programs to use the dongle. Then plug it in again.',
};

function showDecoder({ found, canInstall }) {
  $('decoder').hidden = found || !canInstall;
  if (found) $('decoderNote').textContent = 'The P25 and DMR decoder (dsd-fme) is installed.';
  else if (canInstall) $('decoderNote').textContent = 'FM and AM work now. P25 and DMR also need dsd-fme, which this downloads from its author\'s GitHub page.';
  else $('decoderNote').textContent = 'FM and AM work now. P25 and DMR also need dsd-fme, which isn\'t installed: see "P25 and DMR" in the desktop app\'s guide.';
}

window.desktop.getSettings().then(({ config, channels, decoder, platform, version }) => {
  $('version').textContent = `Version ${version}`;
  const showReceivers = ids => {
    for (const id of RECEIVERS) {
      $(`use-${id}`).checked = ids.includes(id);
      $(`use-${id}`).disabled = ids.length === 1 && ids[0] === id;     // one always stays on
    }
    $('sdr').hidden = !ids.includes('RTL-SDR');
  };
  showReceivers(config.receivers);
  for (const id of RECEIVERS) {
    $(`use-${id}`).addEventListener('change', () => {
      const ids = RECEIVERS.filter(r => $(`use-${r}`).checked);
      showReceivers(ids);
      save({ receivers: ids });
    });
  }
  $('driver').textContent = DRIVER[platform] ?? '';
  showDecoder(decoder);
  $('decoder').addEventListener('click', async () => {
    $('decoder').disabled = true;
    $('decoderNote').textContent = 'Downloading dsd-fme…';
    const result = await window.desktop.installDecoder();
    $('decoder').disabled = false;
    if (result?.error) $('decoderNote').textContent = `Could not install dsd-fme: ${result.error}`;
    else showDecoder({ found: true });
  });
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
