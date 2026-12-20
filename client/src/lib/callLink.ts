/** Links to one call: `/?call=<id>`. Phone notifications open these (see NtfyNotificationService). */

/** The call id in the current URL, or null. */
export const callFromUrl = (): string | null =>
  new URLSearchParams(window.location.search).get('call') || null;

/** Drops the call id from the URL, so reloading later doesn't jump back to an old call. */
export function clearCallFromUrl(): void {
  const url = new URL(window.location.href);
  if (!url.searchParams.has('call')) return;
  url.searchParams.delete('call');
  window.history.replaceState(window.history.state, '', `${url.pathname}${url.search}${url.hash}`);
}
