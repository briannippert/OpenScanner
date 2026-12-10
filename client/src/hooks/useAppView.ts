import { useCallback, useEffect, useState } from 'react';

export type AppView = 'live' | 'map' | 'report';

function viewFromPath(): AppView {
  const path = window.location.pathname.replace(/\/+$/, '');
  if (path === '/map') return 'map';
  if (path === '/report') return 'report';
  return 'live';
}

export function useAppView() {
  const [view, setView] = useState<AppView>(viewFromPath);

  useEffect(() => {
    const onPopState = () => setView(viewFromPath());
    window.addEventListener('popstate', onPopState);
    return () => window.removeEventListener('popstate', onPopState);
  }, []);

  const navigate = useCallback((next: AppView) => {
    if (next === viewFromPath()) return;
    window.history.pushState(null, '', next === 'live' ? '/' : `/${next}`);
    setView(next);
  }, []);

  return {
    view,
    openLiveOps: useCallback(() => navigate('live'), [navigate]),
    openMap: useCallback(() => navigate('map'), [navigate]),
    openReport: useCallback(() => navigate('report'), [navigate]),
  };
}
