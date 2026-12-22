/** The single-key shortcuts, in the order the help lists them. */
export const SHORTCUTS = [
  { action: 'hold', key: 'h', label: 'Hold the current channel, or resume scanning' },
  { action: 'skip', key: 's', label: 'Skip the current transmission' },
  { action: 'mute', key: 'm', label: 'Mute or unmute this browser' },
  { action: 'pause', key: 'k', label: 'Pause or continue the recording' },
  { action: 'next', key: 'n', label: 'Play the next call' },
  { action: 'previous', key: 'p', label: 'Play the previous call' },
  { action: 'help', key: '?', label: 'Show this list' },
] as const;

export type ShortcutAction = typeof SHORTCUTS[number]['action'];

/** The action a key press asks for, or undefined when it is typing or meant for something else on the page. */
export function shortcutFor(e: KeyboardEvent): ShortcutAction | undefined {
  if (e.defaultPrevented || e.repeat || e.ctrlKey || e.metaKey || e.altKey) return undefined;
  const target = e.target instanceof HTMLElement ? e.target : null;
  if (target?.closest('input:not([type=range]):not([type=checkbox]), textarea, select, [contenteditable=true], [role=combobox]')) return undefined;
  // Menus and lists use letters to jump to an item, and a dialog covers what the shortcuts act on.
  if (document.querySelector('[role=dialog], [role=menu], [role=listbox]')) return undefined;
  const key = e.key.toLowerCase();
  return SHORTCUTS.find(s => s.key === key)?.action;
}

/** The command palette's shortcut, as this computer writes it. */
export const paletteShortcut = () => (/Mac|iPhone|iPad/.test(navigator.platform) ? '⌘K' : 'Ctrl+K');
