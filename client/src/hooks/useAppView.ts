import { useCallback, useEffect, useState } from 'react';
import { clearScopeFromUrl, scopeFromUrl, scopeToSearch, type CallScope } from '../lib/callScope';

export type AppView = 'live' | 'map' | 'incidents' | 'report' | 'stats' | 'p25-data' | 'dmr-data';

function viewFromPath(): AppView {
  const path = window.location.pathname.replace(/\/+$/, '');
  if (path === '/map') return 'map';
  if (path === '/incidents') return 'incidents';
  if (path === '/report') return 'report';
  if (path === '/p25-data') return 'p25-data';
  if (path === '/dmr-data') return 'dmr-data';
  if (path === '/stats') return 'stats';
  return 'live';
}

export function useAppView() {
  const [view, setView] = useState<AppView>(viewFromPath);
  // The slice of the call list another page asked for (see callScope.ts).
  const [callScope, setCallScope] = useState<CallScope | null>(() => (viewFromPath() === 'live' ? scopeFromUrl() : null));

  useEffect(() => {
    const onPopState = () => {
      const next = viewFromPath();
      setView(next);
      setCallScope(next === 'live' ? scopeFromUrl() : null);
    };
    window.addEventListener('popstate', onPopState);
    return () => window.removeEventListener('popstate', onPopState);
  }, []);

  const navigate = useCallback((next: AppView) => {
    if (next === viewFromPath()) return;
    window.history.pushState(null, '', next === 'live' ? '/' : `/${next}`);
    setView(next);
  }, []);

  /** Opens the call list on a slice, as a new history entry so Back returns to the page that asked. */
  const openCalls = useCallback((scope: CallScope) => {
    window.history.pushState(null, '', `/${scopeToSearch(scope)}`);
    setCallScope(scope);
    setView('live');
  }, []);

  const clearCallScope = useCallback(() => {
    clearScopeFromUrl();
    setCallScope(null);
  }, []);

  return {
    view,
    callScope, openCalls, clearCallScope,
    openLiveOps: useCallback(() => navigate('live'), [navigate]),
    openMap: useCallback(() => navigate('map'), [navigate]),
    openIncidents: useCallback(() => navigate('incidents'), [navigate]),
    openReport: useCallback(() => navigate('report'), [navigate]),
    openData: useCallback((protocol: 'P25' | 'DMR') => navigate(protocol === 'P25' ? 'p25-data' : 'dmr-data'), [navigate]),
    openStats: useCallback(() => navigate('stats'), [navigate]),
  };
}
