import { render, screen, waitFor } from '@testing-library/react';
import { ThemeProvider } from '@mui/material/styles';
import { beforeEach, expect, it, vi } from 'vitest';
import SettingsManager from './SettingsManager';
import { SETTINGS_INDEX, SETTINGS_PAGES, type SettingsSection } from './settingsSections';
import theme from '../../theme/theme';

const scrollIntoView = vi.fn();
let settings: Record<string, string>;
beforeEach(() => {
  Element.prototype.scrollIntoView = scrollIntoView;
  scrollIntoView.mockClear();
  settings = { EnableTranscription: 'true', AiFeaturesEnabled: 'true', TranscriptionModel: 'small.en', TranscriptionModelStatus: 'ready:small.en', RemoteTranscriptionUrl: 'http://ai' };
  vi.stubGlobal('fetch', vi.fn(async (url: string) => ({
    ok: true,
    json: async () => url.includes('/remote/models') ? []
      : url.includes('/capabilities') ? { supported: true }
      : url.includes('/power') ? { canReboot: true, rebootPending: false, uptimeSeconds: 60 }
      : url.endsWith('/api/settings') ? settings : {},
  })));
});

const open = (section: SettingsSection, setting?: string) => render(
  <ThemeProvider theme={theme}>
    <SettingsManager open onClose={() => {}} section={section} focus={setting ? { setting } : null} onOpenData={() => {}} onOpenTenCodes={() => {}} />
  </ThemeProvider>);

it.each(SETTINGS_INDEX.filter(s => s.setting))('finds $setting on its page', async ({ section, setting }) => {
  // These show only for a remote transcription server.
  if (/^(Main server URL|Extra AI servers|AI call analysis|History calls|Analyze history|Main panel)$/.test(setting!)) settings.TranscriptionBackend = 'remote';
  open(section, setting);
  await waitFor(() => expect(document.querySelector('[data-focused]')).toHaveTextContent(setting!), { timeout: 3000 });
  expect(scrollIntoView).toHaveBeenCalledOnce();
});

it('names the pages as Settings does', async () => {
  open('storage');
  expect(await screen.findByRole('heading', { name: SETTINGS_PAGES.storage })).toBeInTheDocument();
  expect(document.querySelector('[data-focused]')).toBeNull();
});
