const $ = id => document.getElementById(id);

function show(state) {
  if (!state) return;
  document.body.classList.toggle('active', state.active);
  $('name').textContent = state.text;
  $('detail').textContent = [state.frequency?.toFixed(4), state.source && `ID ${state.source}`].filter(Boolean).join('  ');
  $('hold').setAttribute('aria-pressed', state.held);
  $('hold').disabled = !state.connected;
  $('skip').disabled = !state.active;
  $('mute').setAttribute('aria-pressed', state.muted);
}

for (const action of ['hold', 'skip', 'mute', 'mini']) $(action).addEventListener('click', () => window.desktop.action(action));
$('name').addEventListener('dblclick', () => window.desktop.action('open'));
window.desktop.onState(show);
window.desktop.getState().then(show);
