const $ = id => document.getElementById(id);
const VIEWS = {
  none: ['No radio found', 'Connect the DM-1701 and switch it on normally. It must already run RadioFoundry; a radio with Baofeng\'s firmware needs RadioFoundry\'s own installer first.'],
  other: ['Not a DM-1701', 'These changes are only for the Baofeng DM-1701.'],
  current: ['The radio is up to date', 'It has OpenScanner\'s firmware changes.'],
  newer: ['The radio\'s RadioFoundry is newer', 'Installing this would put the radio back to an older version, so OpenScanner won\'t. A later version of this app may have newer firmware.'],
  update: ['Update the radio\'s firmware?', 'This radio runs RadioFoundry without OpenScanner\'s latest changes. They bring:'],
  unfinished: ['The last update didn\'t finish', 'The radio won\'t start until it does. Connect the same radio and finish it. This can be repeated as often as needed.'],
  preparing: ['Getting ready…', 'Reading what the update needs from the radio. Leave it on. The first time this can take a few minutes.'],
  bootloader: ['Put the radio in update mode', 'Its screen stays dark in this mode. The update starts by itself.'],
  writing: ['Writing the firmware…', 'Don\'t unplug the radio or switch it off.'],
  checking: ['Waiting for the radio to start…', 'If it stays dark for half a minute, switch it off and on.'],
  done: ['The radio is updated', 'OpenScanner is using it again.'],
  failed: ['The update didn\'t finish', ''],
};
const SHOWN = {
  about: ['update'], steps: ['bootloader'], progress: ['writing'], install: ['update', 'unfinished'],
  check: ['none', 'other', 'newer', 'failed'], cancel: ['preparing', 'bootloader'], decline: ['update'],
};

let starting = false;
function show({ phase, percent, message, radio, target, log }) {
  [$('title').textContent, $('text').textContent] = VIEWS[phase];
  $('message').textContent = message ?? '';
  for (const [id, phases] of Object.entries(SHOWN)) $(id).hidden = !phases.includes(phase);
  $('progress').value = percent ?? 0;
  // Letting go of the radio takes a few seconds before the first step shows.
  if (!SHOWN.install.includes(phase)) starting = false;
  $('install').textContent = starting ? 'Stopping the scanner…' : phase === 'unfinished' ? 'Finish the update' : 'Update the radio';
  $('install').disabled = $('decline').disabled = starting;
  $('radio').textContent = [radio && `Radio: ${radio.board}, RadioFoundry ${radio.git}${radio.patch ? ` (${radio.patch})` : ''}`, `This app has: ${target}`].filter(Boolean).join(' · ');
  $('details').hidden = !log;
  $('log').textContent = log ?? '';
}

$('install').addEventListener('click', () => { starting = true; window.desktop.getFirmware().then(show); });
for (const id of ['install', 'check', 'cancel', 'decline']) $(id).addEventListener('click', () => window.desktop.firmware(id));
window.desktop.onFirmware(show);
window.desktop.getFirmware().then(show);
