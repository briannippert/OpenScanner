import { render as rtlRender, screen, fireEvent, within, waitFor, act } from '@testing-library/react';
import { ThemeProvider } from '@mui/material/styles';
import type { ReactElement } from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import SettingsManager from './SettingsManager';
import theme from '../../theme/theme';

const fetchMock = vi.fn();
vi.stubGlobal('fetch', fetchMock);

const render = (ui: ReactElement) => rtlRender(<ThemeProvider theme={theme}>{ui}</ThemeProvider>);

/** The row (label + description + control) that holds the given setting label. */
const rowFor = (label: string) => screen.getByText(label).parentElement!.parentElement!;

/** Switch Settings to the page with this name in the section list. */
const goTo = (page: string) =>
  fireEvent.click(within(screen.getByRole('navigation', { name: 'Settings sections' })).getByRole('button', { name: page }));

describe('SettingsManager sections', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    fetchMock.mockResolvedValue({ ok: true, json: async () => ({}) });
  });

  it('restores and saves the live stereo layout', async () => {
    fetchMock.mockImplementation(async () => ({ ok: true, json: async () => ({ StereoLayout: 'halves' }) }));
    render(<SettingsManager open onClose={() => {}} section="audio" />);
    await screen.findByText('Split by halves');
    fireEvent.mouseDown(screen.getByRole('combobox', { name: 'Stereo layout' }));
    fireEvent.click(await screen.findByRole('option', { name: 'Alternate left/right' }));
    await waitFor(() => expect(fetchMock).toHaveBeenCalledWith(expect.stringContaining('/api/settings/StereoLayout'),
      expect.objectContaining({ method: 'POST', body: JSON.stringify('alternate') })));
  });

  it('saves the NFM noise reduction level from Audio', async () => {
    render(<SettingsManager open onClose={() => {}} />);
    await screen.findByRole('heading', { name: 'Transcription' });
    goTo('Audio');
    const level = screen.getByRole('combobox', { name: 'NFM noise reduction' });
    expect(level).toHaveTextContent('Off');
    fireEvent.mouseDown(level);
    fireEvent.click(await screen.findByRole('option', { name: 'Moderate' }));
    await waitFor(() => expect(fetchMock).toHaveBeenCalledWith(expect.stringContaining('/api/settings/NfmNoiseReduction'),
      expect.objectContaining({ method: 'POST', body: JSON.stringify('moderate') })));
  });

  it('shows one page at a time, picked from the list', async () => {
    const onSectionChange = vi.fn();
    render(<SettingsManager open onClose={() => {}} onSectionChange={onSectionChange} />);

    expect(await screen.findByRole('heading', { name: 'Transcription' })).toBeInTheDocument();
    expect(screen.queryByText('Push tone-outs via ntfy')).not.toBeInTheDocument();

    goTo('Notifications');
    expect(screen.getByRole('heading', { name: 'Notifications' })).toBeInTheDocument();
    expect(screen.getByText('Push tone-outs via ntfy')).toBeInTheDocument();
    expect(onSectionChange).toHaveBeenLastCalledWith('notifications');
  });

  it('fills the notification link address from the current page', async () => {
    render(<SettingsManager open onClose={() => {}} section="notifications" />);
    await screen.findByText('OpenScanner Address');
    fireEvent.click(screen.getByRole('button', { name: 'Use current' }));
    await waitFor(() => expect(fetchMock).toHaveBeenCalledWith(expect.stringContaining('/api/settings/NtfyClickUrl'),
      expect.objectContaining({ method: 'POST', body: JSON.stringify(window.location.origin) })));
  });

  it('opens on the page it is given', async () => {
    render(<SettingsManager open onClose={() => {}} section="storage" />);
    expect(await screen.findByRole('heading', { name: 'Recordings & Storage' })).toBeInTheDocument();
  });

  it('shows the version on the Software Update page', async () => {
    fetchMock.mockImplementation((url: string) => Promise.resolve({
      ok: true,
      json: async () => (url.endsWith('/api/system/info') ? { Version: '1.2.3', Commit: 'abc123' } : {}),
    }));
    render(<SettingsManager open onClose={() => {}} section="update" />);

    expect(await screen.findByText('abc123')).toBeInTheDocument();
    expect(await screen.findByRole('button', { name: /Check now/ })).toBeInTheDocument();
  });
});

describe('SettingsManager diagnostics', () => {
  const stats = {
    cpuPercent: 12, memPercent: 34, memUsedMb: 512, memTotalMb: 2048, tempCelsius: 45,
    transcription: { queued: 0, workers: 1 },
  };

  beforeEach(() => {
    vi.clearAllMocks();
    // Only stats answers; every other endpoint fails, so each panel shows its empty state.
    fetchMock.mockImplementation((url: string) => Promise.resolve(
      url.endsWith('/api/system/stats') ? { ok: true, json: async () => stats } : { ok: false, json: async () => ({}) },
    ));
  });

  it('shows System Debug inline, without leaving Settings', async () => {
    const onClose = vi.fn();
    const onDownloadSupport = vi.fn();
    render(<SettingsManager open onClose={onClose} onDownloadSupport={onDownloadSupport} onOpenRfDebug={() => {}} />);

    await screen.findByRole('heading', { name: 'Transcription' });
    goTo('Diagnostics');

    expect(await screen.findByText(/Resources · last/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /Download Support Package/ }));
    expect(onDownloadSupport).toHaveBeenCalled();
    expect(onClose).not.toHaveBeenCalled();
  });

  it('opens RF Spectrum Debug after closing Settings', async () => {
    const calls: string[] = [];
    render(
      <SettingsManager
        open
        onClose={() => calls.push('close settings')}
        onDownloadSupport={() => {}}
        onOpenRfDebug={() => calls.push('open rf debug')}
      />,
    );

    await screen.findByRole('heading', { name: 'Transcription' });
    goTo('Diagnostics');
    fireEvent.click(within(rowFor('RF Spectrum Debug')).getByRole('button', { name: 'Open' }));

    // Settings must get out of the way first: the tool is a dialog of its own.
    expect(calls).toEqual(['close settings', 'open rf debug']);
  });

  it('keeps the transcript and recording downloads with the recordings', async () => {
    render(<SettingsManager open onClose={() => {}} section="storage" />);

    await screen.findByRole('heading', { name: 'Recordings & Storage' });
    const link = within(rowFor('Download transcripts')).getByRole('link', { name: 'Download' });
    expect(link.getAttribute('href')).toMatch(/\/api\/transcription\/export$/);
    expect(link).toHaveAttribute('download');
    const audio = within(rowFor('Download recordings')).getByRole('link', { name: 'Download' });
    expect(audio.getAttribute('href')).toMatch(/\/api\/transcription\/export\/audio$/);
    expect(audio).toHaveAttribute('download');
  });

  it('groups 10-codes and PowerDMS under Call Information', async () => {
    const calls: string[] = [];
    render(<SettingsManager open onClose={() => calls.push('close settings')} section="calls" onOpenTenCodes={() => calls.push('open 10-codes')} />);

    await screen.findByRole('heading', { name: 'Call Information' });
    expect(await screen.findByRole('combobox', { name: 'Default 10-code state' })).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'PowerDMS department' })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Edit 10-codes' }));
    expect(calls).toEqual(['close settings', 'open 10-codes']);
  });

  it('switches the gain when no SDR is listed', async () => {
    fetchMock.mockImplementation((url: string) => Promise.resolve({
      ok: true, json: async () => (url.endsWith('/api/settings') ? { SdrGain: '0' } : {}),
    }));
    render(<SettingsManager open onClose={() => {}} section="radios" />);
    fireEvent.click(await screen.findByRole('button', { name: 'Tuner gain: Manual' }));
    await waitFor(() => expect(fetchMock).toHaveBeenCalledWith(expect.stringContaining('/api/scanner/gain'),
      expect.objectContaining({ method: 'PUT', body: JSON.stringify({ value: 30 }) })));
    expect(screen.getByRole('spinbutton', { name: 'Tuner gain in dB' })).toHaveValue(30);
  });
});

describe('SettingsManager transcription model', () => {
  const show = (status: string) => {
    fetchMock.mockImplementation((url: string) => Promise.resolve({
      ok: true,
      json: async () => (url.endsWith('/api/settings')
        ? { EnableTranscription: 'true', TranscriptionBackend: 'local', TranscriptionModel: 'base.en', TranscriptionModelStatus: status }
        : {}),
    }));
    render(<SettingsManager open onClose={() => {}} />);
  };

  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('warns that calls are not being transcribed, and why', async () => {
    show('error:base.en: Could not download base.en: curl: (6) no host. Calls are not being transcribed.');
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Could not download base.en: curl: (6) no host. Calls are not being transcribed.');
    expect(alert).toHaveClass('MuiAlert-colorError');
  });

  it('says which model stands in for one that failed to download', async () => {
    show('fallback:base.en: Could not download base.en: no route. Using tiny.en until it downloads.');
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Using tiny.en until it downloads.');
    expect(alert).toHaveClass('MuiAlert-colorWarning');
  });

  it('saves the transcription timeout', async () => {
    show('ready:base.en');
    const field = await screen.findByRole('spinbutton', { name: 'Transcription timeout in seconds' });
    expect(field).toHaveValue(600);
    fireEvent.change(field, { target: { value: '900' } });
    fireEvent.blur(field);
    await waitFor(() => expect(fetchMock).toHaveBeenCalledWith(expect.stringContaining('/api/settings/TranscriptionTimeoutSeconds'),
      expect.objectContaining({ method: 'POST', body: JSON.stringify('900') })));
  });

  it('shows no warning when the model is ready', async () => {
    show('ready:base.en');
    expect(await screen.findByText(/Status: Ready/)).toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });
});

describe('SettingsManager AI call analysis', () => {
  const remoteSettings = {
    EnableTranscription: 'true',
    TranscriptionBackend: 'remote',
    RemoteTranscriptionUrl: 'http://whisper.test:8099',
    AiFeaturesEnabled: 'false',
  };

  const respond = (supported: boolean) => (url: string) => {
    const body =
      url.endsWith('/api/settings') ? remoteSettings
      : url.includes('/api/ai/capabilities') ? { supported, enabled: false }
      : url.includes('/api/transcription/remote/models') ? []
      : {};
    return Promise.resolve({ ok: true, json: async () => body });
  };

  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('offers the AI toggle when the remote server supports /transmission', async () => {
    fetchMock.mockImplementation(respond(true));
    render(<SettingsManager open onClose={() => {}} />);

    expect(await screen.findByText('AI call analysis', {}, { timeout: 3000 })).toBeInTheDocument();
    const probe = fetchMock.mock.calls.map(c => String(c[0])).find(u => u.includes('/api/ai/capabilities'));
    expect(probe).toContain(encodeURIComponent('http://whisper.test:8099'));
  });

  it('hides the AI toggle when the remote server does not support it', async () => {
    fetchMock.mockImplementation(respond(false));
    render(<SettingsManager open onClose={() => {}} />);

    await screen.findAllByText('Main server URL');
    // Wait past the debounced probe.
    await new Promise(r => setTimeout(r, 800));
    expect(fetchMock.mock.calls.some(c => String(c[0]).includes('/api/ai/capabilities'))).toBe(true);
    expect(screen.queryByText('AI call analysis')).not.toBeInTheDocument();
  });
});

describe('SettingsManager extra AI servers', () => {
  let saved: Record<string, string>;
  beforeEach(() => {
    vi.clearAllMocks();
    saved = {
      EnableTranscription: 'true', TranscriptionBackend: 'remote', RemoteTranscriptionUrl: 'http://main',
      RemoteTranscriptionModel: 'large', ExtraAiServerUrls: '["http://a"]',
    };
    fetchMock.mockImplementation((url: string) => {
      const extra = url.includes(encodeURIComponent('http://a'));
      const body = url.endsWith('/api/settings') ? saved
        : url.includes('/api/ai/capabilities') ? { supported: extra, enabled: false }
        : url.includes('/remote/models') ? [extra ? { id: 'small', label: 'small' } : { id: 'large', label: 'large' }]
        : url.includes('/remote/health') ? { ok: true, health: { acceleration: 'GPU' } }
        : {};
      return Promise.resolve({ ok: true, json: async () => body });
    });
    render(<SettingsManager open onClose={() => {}} />);
  });
  const expectSaved = (urls: string[]) => waitFor(() => expect(fetchMock).toHaveBeenCalledWith(
    expect.stringContaining('/api/settings/ExtraAiServerUrls'),
    expect.objectContaining({ method: 'POST', body: JSON.stringify(JSON.stringify(urls)) })), { timeout: 3000 });

  it('adds, edits and removes one', async () => {
    fireEvent.click(await screen.findByRole('button', { name: 'Add server' }));
    fireEvent.change(await screen.findByRole('textbox', { name: 'Extra server 2 URL' }), { target: { value: 'http://b' } });
    await expectSaved(['http://a', 'http://b']);
    fireEvent.click(screen.getByRole('button', { name: 'Remove extra server 1' }));
    await expectSaved(['http://b']);
    expect(screen.getByRole('textbox', { name: 'Extra server 1 URL' })).toHaveValue('http://b');
  });

  it('tests one', async () => {
    await screen.findByRole('textbox', { name: 'Extra server 1 URL' });
    fireEvent.click(screen.getAllByRole('button', { name: 'Test' })[1]);
    await waitFor(() => expect(fetchMock.mock.calls.some(c => String(c[0]).endsWith(`/remote/health?url=${encodeURIComponent('http://a')}`))).toBe(true));
  });

  it('warns about a missing model, and offers analysis when only an extra server does', async () => {
    expect(await screen.findByText(/The model large is not installed on this server/, {}, { timeout: 3000 })).toBeInTheDocument();
    expect(await screen.findByText('AI call analysis')).toBeInTheDocument();
  });
});

describe('SettingsManager reboot', () => {
  const respond = (power: object, rebootOk = true) => (url: string, init?: RequestInit) => {
    if (url.endsWith('/api/system/reboot') && init?.method === 'POST') {
      return Promise.resolve({
        ok: rebootOk,
        json: async () => (rebootOk ? { ...power, rebootPending: true } : { message: 'Not on this box.' }),
      });
    }
    const body = url.endsWith('/api/system/power') ? power : {};
    return Promise.resolve({ ok: true, json: async () => body });
  };

  /** The Reboot row, once the power status has loaded. Its label is a <p>; the button says Reboot too. */
  const rebootRow = async () => (await screen.findByText('Reboot', { selector: 'p' })).parentElement!.parentElement!;

  beforeEach(() => vi.clearAllMocks());

  it('reboots only after the confirmation', async () => {
    fetchMock.mockImplementation(respond({ canReboot: true, rebootPending: false }));
    render(<SettingsManager open onClose={() => {}} section="power" />);

    fireEvent.click(within(await rebootRow()).getByRole('button', { name: 'Reboot' }));
    const posted = () => fetchMock.mock.calls.filter(([u]) => String(u).endsWith('/api/system/reboot'));
    expect(posted()).toHaveLength(0);

    const dialog = await screen.findByRole('dialog', { name: /Reboot\?/ });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Reboot' }));

    expect(await screen.findByText(/The page reconnects once it is back up/)).toBeInTheDocument();
    expect(posted()).toHaveLength(1);
    expect(await within(await rebootRow()).findByRole('button', { name: 'Reboot' })).toBeDisabled();
  });

  it('shows how long the device has been up', async () => {
    fetchMock.mockImplementation(respond({ canReboot: true, rebootPending: false, uptimeSeconds: 2 * 86_400 + 5 * 3600 + 120 }));
    render(<SettingsManager open onClose={() => {}} section="power" />);

    expect(await screen.findByText('Uptime')).toBeInTheDocument();
    expect(screen.getByText('2d 5h')).toBeInTheDocument();
    expect(screen.getByText(/^Running since /)).toBeInTheDocument();
  });

  it('disables the button and says why when the server cannot reboot', async () => {
    fetchMock.mockImplementation(respond({ canReboot: false, reason: 'Running from a source checkout.', rebootPending: false }));
    render(<SettingsManager open onClose={() => {}} section="power" />);

    expect(await screen.findByText('Running from a source checkout.')).toBeInTheDocument();
    expect(within(await rebootRow()).getByRole('button', { name: 'Reboot' })).toBeDisabled();
  });

  it('shows the server refusal in the dialog', async () => {
    fetchMock.mockImplementation(respond({ canReboot: true, rebootPending: false }, false));
    render(<SettingsManager open onClose={() => {}} section="power" />);

    fireEvent.click(within(await rebootRow()).getByRole('button', { name: 'Reboot' }));
    const dialog = await screen.findByRole('dialog', { name: /Reboot\?/ });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Reboot' }));

    expect(await within(dialog).findByText('Not on this box.')).toBeInTheDocument();
  });
});

describe('SettingsManager display', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    localStorage.clear();
    fetchMock.mockResolvedValue({ ok: true, json: async () => ({}) });
  });

  it('switches the dashboard layout, starting on Ops', async () => {
    render(<SettingsManager open onClose={() => {}} />);
    goTo('Display');
    const layout = await screen.findByRole('tablist', { name: 'Dashboard layout' });
    expect(within(layout).getByRole('tab', { name: 'Ops' })).toHaveAttribute('aria-selected', 'true');

    fireEvent.click(within(layout).getByRole('tab', { name: 'Classic' }));
    expect(within(layout).getByRole('tab', { name: 'Classic' })).toHaveAttribute('aria-selected', 'true');
    expect(localStorage.getItem('dashboardLayout')).toBe('classic');
  });

  it('chooses what the main panel lists, only while AI call analysis is on', async () => {
    let ai = 'true';
    fetchMock.mockImplementation(async (url: string) => ({ ok: true, json: async () => (
      url.endsWith('/api/settings') ? { TranscriptionBackend: 'remote', RemoteTranscriptionUrl: 'http://ai', AiFeaturesEnabled: ai }
        : url.includes('/capabilities') ? { supported: true } : url.includes('/remote/models') ? [] : {}) }));
    const { unmount } = render(<SettingsManager open onClose={() => {}} />);
    goTo('Display');
    const panel = await screen.findByRole('tablist', { name: 'Main panel' });
    expect(within(panel).getByRole('tab', { name: 'Calls' })).toHaveAttribute('aria-selected', 'true');
    fireEvent.click(within(panel).getByRole('tab', { name: 'Split' }));
    expect(within(panel).getByRole('tab', { name: 'Split' })).toHaveAttribute('aria-selected', 'true');
    expect(localStorage.getItem('dashboardMainPanel')).toBe('split');
    unmount();

    ai = 'false';
    fetchMock.mockClear();
    render(<SettingsManager open onClose={() => {}} />);
    goTo('Display');
    await screen.findByRole('tablist', { name: 'Dashboard layout' });
    await waitFor(() => expect(fetchMock.mock.calls.some(c => String(c[0]).includes('/capabilities'))).toBe(true));
    await act(async () => {});
    expect(screen.queryByText('Main panel')).not.toBeInTheDocument();
  });
});

describe('SettingsManager saving', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.useRealTimers();
  });

  const posts = (key: string) => fetchMock.mock.calls
    .filter(([u, init]) => String(u).endsWith(`/api/settings/${key}`) && init?.method === 'POST')
    .map(([, init]) => JSON.parse(init.body));

  it('saves a typed value once, after typing pauses', async () => {
    fetchMock.mockResolvedValue({ ok: true, json: async () => ({ NtfyEnabled: 'true' }) });
    render(<SettingsManager open onClose={() => {}} section="notifications" />);
    await screen.findByText('Topic');
    const topic = within(rowFor('Topic')).getByRole('textbox');
    vi.useFakeTimers();
    for (const value of ['f', 'fi', 'fir', 'fire']) fireEvent.change(topic, { target: { value } });
    expect(posts('NtfyTopic')).toEqual([]);
    await act(async () => { vi.advanceTimersByTime(600); });
    vi.useRealTimers();
    await waitFor(() => expect(posts('NtfyTopic')).toEqual(['fire']));
  });

  it('puts the saved value back when the server rejects a change', async () => {
    fetchMock.mockImplementation(async (_url: string, init?: RequestInit) =>
      init?.method === 'POST'
        ? { ok: false, status: 400, json: async () => ({}) }
        : { ok: true, json: async () => ({ StereoLayout: 'halves' }) });
    render(<SettingsManager open onClose={() => {}} section="audio" />);
    await screen.findByText('Split by halves');
    fireEvent.mouseDown(screen.getByRole('combobox', { name: 'Stereo layout' }));
    fireEvent.click(await screen.findByRole('option', { name: 'Alternate left/right' }));

    expect(await screen.findByText(/Could not save StereoLayout/)).toBeInTheDocument();
    expect(screen.getByRole('combobox', { name: 'Stereo layout' })).toHaveTextContent('Split by halves');
  });
});
