import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { describe, it, expect, vi } from 'vitest';
import OpsChannelList from './OpsChannelList';
import type { Channel } from '../../types';

const channel: Channel = { id: 1, frequency: 155, alphaTag: 'Fire', description: '', license: '', type: 'RM', tone: '', mode: 'NFM', tag: '', avoid: false, groupId: 3 };

describe('scan groups on the dashboard', () => {
  it('starts collapsed, expands channels, and toggles group avoidance', async () => {
    const group = { id: 3, name: 'Dispatch', avoid: false };
    const fetchMock = vi.fn(async (_url: string, options?: RequestInit) => ({ ok: true, json: async () => options?.method === 'PUT' ? {} : [group] }));
    vi.stubGlobal('fetch', fetchMock);
    render(<OpsChannelList rows={[{ channel, active: false, signal: 0, held: false, count: 0 }]} loaded onHold={() => {}} onToggleAvoid={() => {}} onEdit={() => {}} />);
    const expand = await screen.findByRole('button', { name: 'Expand Dispatch' });
    expect(screen.queryByText('Fire')).not.toBeInTheDocument();
    fireEvent.click(expand);
    expect(screen.getByText('Fire')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Avoid group Dispatch' }));
    await waitFor(() => expect(fetchMock).toHaveBeenCalledWith('/api/scan-groups/3', expect.objectContaining({ method: 'PUT', body: expect.stringContaining('"avoid":true') })));
    fireEvent.click(screen.getByRole('button', { name: 'Collapse Dispatch' }));
    expect(screen.queryByText('Fire')).not.toBeInTheDocument();
  });
});

it('shows recent successful P25 link checks on the channel row', async () => {
  vi.stubGlobal('fetch', vi.fn(async () => ({ ok: true, json: async () => [] })));
  const ch = { ...channel, mode: 'P25', groupId: null };
  const live = { channel: ch, isActive: false, isRecording: false, signalStrength: -30, quality: { checks: 67, errors: 10 } };
  render(<OpsChannelList rows={[{ channel: ch, live, active: false, signal: 0, held: false, count: 0 }]} loaded onHold={() => {}} onToggleAvoid={() => {}} onEdit={() => {}} />);
  expect(await screen.findByText('LC 57/67')).toBeInTheDocument();
});
