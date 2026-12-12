import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { groupsChanged } from '../../hooks/useScanGroups';
import ChannelTransfer from './ChannelTransfer';

afterEach(() => { vi.unstubAllGlobals(); vi.restoreAllMocks(); });

describe('SDR channel transfers', () => {
  it.each([true, false])('refreshes once only on successful CSV import (success=%s)', async ok => {
    const fetch = vi.fn().mockResolvedValue({
      ok, json: async () => ({ added: 1, skipped: 0 }), text: async () => 'Import failed',
    });
    vi.stubGlobal('fetch', fetch);
    const refresh = vi.fn();
    window.addEventListener(groupsChanged, refresh);
    try {
      render(<ChannelTransfer />);
      fireEvent.click(screen.getByText('Import / export'));
      const file = { name: 'channels.csv', text: async () => 'frequency,alphaTag,mode,highPriority\n155,Fire,FM,true' };
      fireEvent.change(screen.getByLabelText('Choose file'), { target: { files: [file] } });
      fireEvent.click(await screen.findByRole('button', { name: 'Import channels' }));
      await screen.findByText(ok ? /Imported 1 channels/ : /Import failed/);
      expect(fetch).toHaveBeenCalledTimes(1);
      expect(JSON.parse(fetch.mock.calls[0][1].body)).toEqual({
        mode: 'merge', version: 1, channels: [{ frequency: 155, alphaTag: 'Fire', mode: 'FM', highPriority: true }],
      });
      expect(refresh).toHaveBeenCalledTimes(ok ? 1 : 0);
    } finally {
      window.removeEventListener(groupsChanged, refresh);
    }
  });
});

describe('transfer safeguards', () => {
  it('cancels replacement before reading the file or contacting the server', async () => {
    const fetch = vi.fn();
    vi.stubGlobal('fetch', fetch);
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false);
    render(<ChannelTransfer />);
    fireEvent.click(screen.getByText('Import / export'));
    fireEvent.mouseDown(await screen.findByRole('combobox', { name: 'How to import' }));
    fireEvent.click(screen.getByRole('option', { name: 'Replace SDR channels' }));
    const file = { name: 'channels.json', text: vi.fn() };
    fireEvent.change(screen.getByLabelText('Choose file'), { target: { files: [file] } });
    fireEvent.click(screen.getByRole('button', { name: 'Import channels' }));
    expect(confirm).toHaveBeenCalledOnce();
    expect(file.text).not.toHaveBeenCalled();
    expect(fetch).not.toHaveBeenCalled();
  });

  it.each([false, true])('requests keys only with explicit consent (includeKeys=%s)', async includeKeys => {
    const fetch = vi.fn().mockResolvedValue({ ok: true, json: async () => ({ version: 1, channels: [] }) });
    vi.stubGlobal('fetch', fetch);
    const revoke = vi.fn();
    class DownloadURL extends URL {
      static createObjectURL = () => 'blob:test';
      static revokeObjectURL = revoke;
    }
    vi.stubGlobal('URL', DownloadURL);
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});
    render(<ChannelTransfer />);
    fireEvent.click(screen.getByText('Import / export'));
    if (includeKeys) {
      fireEvent.click(screen.getByLabelText('Include encryption keys'));
      expect(screen.getByText(/will contain secret keys/)).toBeVisible();
    }
    fireEvent.click(await screen.findByRole('button', { name: 'Export JSON' }));
    await waitFor(() => expect(click).toHaveBeenCalledOnce());
    expect(fetch).toHaveBeenCalledWith('/api/channels/transfer?includeKeys=' + includeKeys);
    expect(revoke).toHaveBeenCalledWith('blob:test');
  });
});
