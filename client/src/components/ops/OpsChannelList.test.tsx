import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { describe, it, expect, vi } from 'vitest';
import { MuteContext } from '../channels/MuteContext';
import OpsChannelList from './OpsChannelList';
import type { Channel } from '../../types';

const channel: Channel = { id: 1, frequency: 155, alphaTag: 'Fire', description: '', license: '', type: 'RM', tone: '', mode: 'NFM', tag: '', avoid: false, groupId: 3 };

describe('scan groups on the dashboard', () => {
  it('toggles live mute while the group stays collapsed and included in scanning', async () => {
    const group = { id: 3, name: 'Dispatch', avoid: false };
    vi.stubGlobal('fetch', vi.fn(async () => ({ ok: true, json: async () => [group] })));
    const changeMute = vi.fn();
    const view = (muted: number) => (
      <MuteContext.Provider value={{ channels: [channel], scanMutes: [{ ...group, muted }], mutedGroups: [], changeMute }}>
        <OpsChannelList rows={[{ channel, active: false, signal: 0, held: false, count: 0 }]}
          loaded onHold={() => {}} onToggleAvoid={() => {}} onEdit={() => {}} />
      </MuteContext.Provider>
    );
    const { rerender } = render(view(0));
    expect(screen.queryByRole('button', { name: /Mute groups/i })).not.toBeInTheDocument();
    fireEvent.click(await screen.findByRole('button', { name: 'Mute group Dispatch', pressed: false }));
    expect(changeMute).toHaveBeenCalledWith(3);
    rerender(view(1));
    expect(screen.getByRole('button', { name: 'Avoid group Dispatch', pressed: false })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Expand Dispatch', expanded: false })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Unmute group Dispatch', pressed: true }));
    expect(changeMute).toHaveBeenCalledTimes(2);
  });

  it('redraws only when a row changes', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => ({ ok: true, json: async () => [] })));
    const drawn = vi.fn();
    // Drawing the list looks up each channel's service, which reads its tag.
    const watched = { ...channel, get tag() { drawn(); return ''; } };
    const onHold = () => {}, onToggleAvoid = () => {}, onEdit = () => {};
    const view = (signal: number, active = false) => (
      <OpsChannelList rows={[{ channel: watched, active, signal, held: false, count: 0 }]} loaded onHold={onHold} onToggleAvoid={onToggleAvoid} onEdit={onEdit} />
    );
    const { rerender } = render(view(0));
    await screen.findByText('Fire');
    await waitFor(() => expect(fetch).toHaveBeenCalled());
    drawn.mockClear();
    rerender(view(0.2));
    expect(drawn).not.toHaveBeenCalled();
    rerender(view(40, true));
    expect(drawn).toHaveBeenCalled();
    expect(screen.getByText('LIVE')).toBeInTheDocument();
  });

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

  it('names live channels on a collapsed group and remembers which groups are open', async () => {
    localStorage.removeItem('opsExpandedGroups');
    vi.stubGlobal('fetch', vi.fn(async () => ({ ok: true, json: async () => [{ id: 3, name: 'Dispatch', avoid: false }] })));
    const list = (active: boolean) => <OpsChannelList rows={[{ channel, active, signal: 0, held: false, count: 0 }]}
      loaded onHold={() => {}} onToggleAvoid={() => {}} onEdit={() => {}} />;
    const { rerender, unmount } = render(list(false));
    const expand = await screen.findByRole('button', { name: 'Expand Dispatch' });
    expect(screen.queryByText(/1 live:/)).not.toBeInTheDocument();
    rerender(list(true));
    expect(expand).toHaveAccessibleDescription('1 live: Fire');
    fireEvent.click(expand);
    unmount();
    render(list(true));
    expect(await screen.findByRole('button', { name: 'Collapse Dispatch' })).toBeInTheDocument();
    localStorage.removeItem('opsExpandedGroups');
  });
});

it('shows recent successful P25 link checks on the channel row', async () => {
  vi.stubGlobal('fetch', vi.fn(async () => ({ ok: true, json: async () => [] })));
  const ch = { ...channel, mode: 'P25', groupId: null };
  const live = { channel: ch, isActive: false, isRecording: false, signalStrength: -30, quality: { checks: 67, errors: 10 } };
  render(<OpsChannelList rows={[{ channel: ch, live, active: false, signal: 0, held: false, count: 0 }]} loaded onHold={() => {}} onToggleAvoid={() => {}} onEdit={() => {}} />);
  expect(await screen.findByText('LC 57/67')).toBeInTheDocument();
});

it('keeps Avoid in the row menu, and on the row while it is on', async () => {
  vi.stubGlobal('fetch', vi.fn(async () => ({ ok: true, json: async () => [] })));
  const onToggleAvoid = vi.fn();
  const list = (avoid: boolean) => <OpsChannelList rows={[{ channel: { ...channel, groupId: null, avoid }, active: false, signal: 0, held: false, count: 0 }]}
    loaded onHold={() => {}} onToggleAvoid={onToggleAvoid} onEdit={() => {}} />;
  const { rerender } = render(list(false));
  expect(await screen.findByRole('button', { name: 'Hold Fire' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Stop avoiding Fire' })).not.toBeInTheDocument();
  fireEvent.click(screen.getByRole('button', { name: 'More actions for Fire' }));
  fireEvent.click(screen.getByRole('menuitem', { name: /^Avoid/ }));
  expect(onToggleAvoid).toHaveBeenCalledTimes(1);
  await waitFor(() => expect(screen.queryByRole('menu')).not.toBeInTheDocument());
  rerender(list(true));
  fireEvent.click(screen.getByRole('button', { name: 'Stop avoiding Fire' }));
  expect(onToggleAvoid).toHaveBeenCalledTimes(2);
});
