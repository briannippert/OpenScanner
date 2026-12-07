/** Whether the page runs in the desktop app, which updates itself and has no server to reboot. */
export const isDesktopApp = (): boolean => / OpenScannerDesktop\//.test(navigator.userAgent);
