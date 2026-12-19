import { render as rtlRender, screen, fireEvent } from '@testing-library/react';
import { ThemeProvider } from '@mui/material/styles';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import ChannelManager from './ChannelManager';
import theme from '../../theme/theme';
import { keyListError, keysForMode } from '../../lib/channelKeys';
import type { Channel } from '../../types';

vi.stubGlobal('fetch', vi.fn().mockResolvedValue({ ok: false, status: 500, json: async () => ({}), text: async () => '' }));

const channel = (over: Partial<Channel> = {}): Channel => ({
  id: 1, frequency: 155, alphaTag: 'Tac', description: '', license: '', type: 'RM', tone: '', mode: 'P25', tag: '', avoid: false, ...over,
});

const onSave = vi.fn();
const openEditor = (ch: Channel) => {
  rtlRender(
    <ThemeProvider theme={theme}>
      <ChannelManager open onClose={() => {}} channels={[ch]} onSave={onSave} onDelete={() => {}} />
    </ThemeProvider>,
  );
  fireEvent.click(screen.getByRole('button', { name: 'Edit Tac' }));
};
const submit = () => fireEvent.submit(document.getElementById('channel-form')!);

describe('channel encryption keys', () => {
  beforeEach(() => onSave.mockClear());

  it('adds a key with a hex key ID', () => {
    openEditor(channel());
    fireEvent.click(screen.getByRole('button', { name: 'Advanced' }));
    fireEvent.click(screen.getByRole('button', { name: 'Add key' }));
    fireEvent.change(screen.getByLabelText(/Key ID/), { target: { value: '1f' } });
    fireEvent.change(screen.getByLabelText(/^Key(?! ID)/), { target: { value: 'ab '.repeat(32) } });
    submit();
    expect(onSave.mock.calls[0][0].encryptionKeys).toEqual([
      expect.objectContaining({ type: 'aes256', keyId: 0x1f, key: 'ab'.repeat(32) }),
    ]);
  });

  it('keeps a saved key that is left alone', () => {
    openEditor(channel({ encryptionKeys: [{ type: 'adp', keyId: 5, hasKey: true }] }));
    const key = () => screen.getByLabelText(/^Key(?! ID)/);
    expect(key()).toHaveValue('');
    expect(key()).toHaveAttribute('type', 'password');
    expect(key()).not.toBeRequired();
    submit();
    expect(onSave.mock.calls[0][0].encryptionKeys).toEqual([{ type: 'adp', keyId: 5, hasKey: true }]);
  });

  it('requires the key again when the ID changes', () => {
    openEditor(channel({ encryptionKeys: [{ type: 'adp', keyId: 5, hasKey: true }] }));
    fireEvent.change(screen.getByLabelText(/Key ID/), { target: { value: '6' } });
    expect(screen.getByLabelText(/^Key(?! ID)/)).toBeRequired();
  });

  it('removes a key by saving an empty list', () => {
    openEditor(channel({ encryptionKeys: [{ type: 'adp', keyId: 5, hasKey: true }] }));
    fireEvent.click(screen.getByRole('button', { name: 'Advanced' }));
    fireEvent.click(screen.getByRole('button', { name: 'Remove key 1' }));
    submit();
    expect(onSave.mock.calls[0][0].encryptionKeys).toEqual([]);
  });

  it('does not offer keys on analog channels', () => {
    openEditor(channel({ mode: 'NFM' }));
    expect(screen.queryByText('Encryption keys')).not.toBeInTheDocument();
  });

  it('opens Advanced for a field the browser rejects', () => {
    openEditor(channel({ encryptionKeys: [{ type: 'adp', keyId: 5 }] }));
    expect(screen.queryByRole('button', { name: 'Add key' })).not.toBeInTheDocument();
    fireEvent.invalid(screen.getByLabelText(/^Key(?! ID)/));
    expect(screen.getByRole('button', { name: 'Add key' })).toBeInTheDocument();
  });

  it('blocks a list with a repeated ID, without hiding why', () => {
    openEditor(channel({ encryptionKeys: [{ type: 'adp', keyId: 5, hasKey: true }, { type: 'des', keyId: 5, hasKey: true }] }));
    expect(screen.getByRole('alert')).toHaveTextContent('Key ID 5 is used twice.');
    submit();
    expect(onSave).not.toHaveBeenCalled();
  });

  it('knows which keys belong to a mode and can share a channel', () => {
    expect(keysForMode([{ type: 'adp', keyId: 1 }, { type: 'aes256', keyId: 2 }], 'DMR')).toEqual([{ type: 'aes256', keyId: 2 }]);
    expect(keyListError([{ type: 'basic', keyId: 0 }, { type: 'rc4', keyId: 1 }])).toMatch(/only key/);
    expect(keyListError([{ type: 'adp', keyId: 1 }, { type: 'adp', keyId: 2 }])).toBeNull();
  });
});
