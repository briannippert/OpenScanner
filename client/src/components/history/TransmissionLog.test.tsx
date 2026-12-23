import { render, screen, fireEvent, waitFor, within, act } from '@testing-library/react';
import { useState } from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import TransmissionLog from './TransmissionLog';
import type { CallLog } from '../../types';
import { channelColor } from '../ops/opsData';
import { formatLogTime } from './logShared';

// Mock fetch
const fetchMock = vi.fn();
vi.stubGlobal('fetch', fetchMock);

describe('TransmissionLog Component', () => {
    const mockOnPlay = vi.fn();
    const mockOnDelete = vi.fn();
    const mockLogs: CallLog[] = [
        {
            id: '1',
            frequency: 155.000,
            timestamp: '2023-10-27T10:00:00Z',
            audio_path: 'audio1.wav',
            alphaTag: 'Police Dispatch',
            description: 'Main Dispatch',
            duration: 5.5,
            sourceID: 101
        },
        {
            id: '2',
            frequency: 156.000,
            timestamp: '2023-10-27T10:05:00Z',
            audio_path: 'audio2.wav',
            alphaTag: 'Fire Dispatch',
            description: 'Fireground 1',
            duration: 3.2,
            sourceID: 202
        }
    ];

    beforeEach(() => {
        vi.clearAllMocks();
        // Default mock for years fetch
        fetchMock.mockResolvedValue({
            json: async () => []
        });
    });

    const waitForInit = async () => {
        await waitFor(() => expect(fetchMock).toHaveBeenCalledWith('/api/history/years'));
    };

    it('renders search bar', async () => {
        render(<TransmissionLog liveLogs={[]} playingId={null} onPlay={mockOnPlay} onDelete={mockOnDelete} />);
        await waitForInit();
        expect(screen.getByPlaceholderText('Search logs…')).toBeInTheDocument();
    });

    it('displays live logs in "Recent Activity"', async () => {
        render(<TransmissionLog liveLogs={mockLogs} playingId={null} onPlay={mockOnPlay} onDelete={mockOnDelete} />);
        await waitForInit();
        
        // Check if logs are visible (Recent Activity is open by default)
        expect(screen.getByText('Police Dispatch')).toBeInTheDocument();
        expect(screen.getByText('Fire Dispatch')).toBeInTheDocument();
    });

    it('displays "No recent activity" when liveLogs is empty', async () => {
        render(<TransmissionLog liveLogs={[]} playingId={null} onPlay={mockOnPlay} onDelete={mockOnDelete} />);
        await waitForInit();
        expect(screen.getByText('No recent activity')).toBeInTheDocument();
    });

    it('calls onPlay when play button is clicked', async () => {
        render(<TransmissionLog liveLogs={mockLogs} playingId={null} onPlay={mockOnPlay} onDelete={mockOnDelete} />);
        await waitForInit();
        
        // Find play buttons (using the icon would be ideal, but finding by role or test id is standard)
        // Since we don't have test-ids, we can assume the buttons are there.
        // Let's get the PlayCircleOutline icons (rendered as buttons in MUI)
        // Or better, interact with the list item secondary action.
        
        // Getting all buttons
        // Filter for the one that likely triggers play (usually the first one in the item)
        // In the component: IconButton for play is first in secondary action
        
        // A more robust way might be to add data-testid to the component, but we can try to find by specific text or behavior if possible.
        // Let's try to click the first play button we find in the logs.
        // We know there are 2 logs.
        
        // Actually, we can assume the play button is present if audio_path is present.
        // Let's look for the row "Police Dispatch" and find the button within it.
        const row = screen.getByText('Police Dispatch').closest('li');
        expect(row).toBeInTheDocument();
        
        if (row) {
             const buttonsInRow = row.querySelectorAll('button');
             // 0: Star, 1: Play, 2: Delete
             fireEvent.click(buttonsInRow[1]);
             expect(mockOnPlay).toHaveBeenCalledWith('1', 'audio1.wav', 5.5, 'Police Dispatch');
        }
    });

    it('asks for confirmation before deleting, then calls onDelete', async () => {
        render(<TransmissionLog liveLogs={mockLogs} playingId={null} onPlay={mockOnPlay} onDelete={mockOnDelete} />);
        await waitForInit();

        const row = screen.getByText('Fire Dispatch').closest('li') as HTMLElement;
        fireEvent.click(within(row).getByRole('button', { name: 'Delete recording' }));

        // Nothing is deleted until the dialog is confirmed.
        expect(mockOnDelete).not.toHaveBeenCalled();
        const dialog = await screen.findByRole('dialog');
        expect(within(dialog).getByText('Delete recording?')).toBeInTheDocument();

        fireEvent.click(within(dialog).getByRole('button', { name: 'Delete' }));
        expect(mockOnDelete).toHaveBeenCalledWith('2');
    });

    it('does not delete when the confirmation is cancelled', async () => {
        render(<TransmissionLog liveLogs={mockLogs} playingId={null} onPlay={mockOnPlay} onDelete={mockOnDelete} />);
        await waitForInit();

        const row = screen.getByText('Fire Dispatch').closest('li') as HTMLElement;
        fireEvent.click(within(row).getByRole('button', { name: 'Delete recording' }));
        const dialog = await screen.findByRole('dialog');
        fireEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));

        expect(mockOnDelete).not.toHaveBeenCalled();
    });

    it('searches logs when typing in search bar', async () => {
        const mockSearchResults = [
            {
                id: '3',
                frequency: 155.000,
                timestamp: '2023-01-01T12:00:00Z',
                alphaTag: 'Search Result',
                duration: 2.0
            }
        ];

        fetchMock.mockImplementation((url) => {
            if (url.includes('/api/transmissions?q=')) {
                return Promise.resolve({
                    json: async () => ({ items: mockSearchResults, nextCursor: null })
                });
            }
            return Promise.resolve({ json: async () => [] });
        });

        render(<TransmissionLog liveLogs={[]} playingId={null} onPlay={mockOnPlay} onDelete={mockOnDelete} />);
        
        const searchInput = screen.getByPlaceholderText('Search logs…');
        fireEvent.change(searchInput, { target: { value: 'Search' } });

        await waitFor(() => {
            expect(fetchMock).toHaveBeenCalledWith(
                expect.stringContaining('/api/transmissions?q=Search'),
                expect.objectContaining({ signal: expect.any(AbortSignal) }),
            );
            expect(screen.getByText('Search Result')).toBeInTheDocument();
        });
    });

    it('ignores a slow search response once the query has changed', async () => {
        // The first query's response is held back until after the second has rendered.
        let releaseFirst: (rows: CallLog[]) => void = () => {};
        const row = (id: string, alphaTag: string): CallLog =>
            ({ id, frequency: 155, timestamp: '2023-01-01T12:00:00Z', alphaTag, description: '', duration: 2 });

        fetchMock.mockImplementation((url: string, init?: RequestInit) => {
            if (url.includes('q=first')) {
                return new Promise((resolve, reject) => {
                    init?.signal?.addEventListener('abort', () => reject(new DOMException('aborted', 'AbortError')));
                    releaseFirst = rows => resolve({ json: async () => ({ items: rows, nextCursor: null }) });
                });
            }
            if (url.includes('q=second')) return Promise.resolve({ json: async () => ({ items: [row('s', 'Second Result')], nextCursor: null }) });
            return Promise.resolve({ json: async () => [] });
        });

        render(<TransmissionLog liveLogs={[]} playingId={null} onPlay={mockOnPlay} onDelete={mockOnDelete} />);
        const searchInput = screen.getByPlaceholderText('Search logs…');

        fireEvent.change(searchInput, { target: { value: 'first' } });
        await waitFor(() => expect(fetchMock).toHaveBeenCalledWith(expect.stringContaining('q=first'), expect.anything()));

        fireEvent.change(searchInput, { target: { value: 'second' } });
        await screen.findByText('Second Result');

        await act(async () => { releaseFirst([row('f', 'First Result')]); });
        expect(screen.queryByText('First Result')).not.toBeInTheDocument();
        expect(screen.getByText('Second Result')).toBeInTheDocument();
    });

    it('clears the search with the clear button', async () => {
        fetchMock.mockImplementation(() => Promise.resolve({ json: async () => [] }));
        render(<TransmissionLog liveLogs={mockLogs} playingId={null} onPlay={mockOnPlay} onDelete={mockOnDelete} />);
        await waitForInit();

        const searchInput = screen.getByPlaceholderText('Search logs…') as HTMLInputElement;
        expect(screen.queryByRole('button', { name: 'Clear search' })).not.toBeInTheDocument();

        fireEvent.change(searchInput, { target: { value: 'abc' } });
        fireEvent.click(screen.getByRole('button', { name: 'Clear search' }));

        expect(searchInput.value).toBe('');
        await waitFor(() => expect(screen.getByText('Police Dispatch')).toBeInTheDocument());
    });
    // The app re-renders on every scanner state update (up to 10/s). The log panel
    // holds up to 100 rows of MUI components, so it must sit those renders out.
    // Every row with a source ID resolves its display name through `nameFor` while
    // rendering, so counting those calls counts row renders.
    const hundredLogs: CallLog[] = Array.from({ length: 100 }, (_, i) => ({
        ...mockLogs[0], id: `log-${i}`, alphaTag: `Channel ${i}`,
    }));

    it('does not re-render when its parent re-renders with the same props', async () => {
        const nameFor = vi.fn();
        const Parent = () => {
            const [tick, setTick] = useState(0);
            return (
                <>
                    <button onClick={() => setTick(t => t + 1)}>tick {tick}</button>
                    <TransmissionLog liveLogs={hundredLogs} playingId={null} onPlay={mockOnPlay} onDelete={mockOnDelete} nameFor={nameFor} />
                </>
            );
        };
        render(<Parent />);
        await waitForInit();
        expect(screen.getByText('Channel 99')).toBeInTheDocument();
        expect(nameFor).toHaveBeenCalled();
        nameFor.mockClear();

        fireEvent.click(screen.getByText('tick 0'));
        fireEvent.click(screen.getByText('tick 1'));

        expect(screen.getByText('tick 2')).toBeInTheDocument();
        expect(nameFor).not.toHaveBeenCalled();
    });

    it('re-renders only the affected row when playback starts', async () => {
        const nameFor = vi.fn();
        const props = { liveLogs: hundredLogs, onPlay: mockOnPlay, onDelete: mockOnDelete, nameFor };
        const { rerender } = render(<TransmissionLog {...props} playingId={null} />);
        await waitForInit();
        nameFor.mockClear();
        rerender(<TransmissionLog {...props} playingId="log-0" />);
        const callsForOneRow = nameFor.mock.calls.length;
        expect(callsForOneRow).toBeGreaterThan(0);

        // Moving playback to another row touches two rows (old and new), not 100.
        nameFor.mockClear();
        rerender(<TransmissionLog {...props} playingId="log-50" />);
        expect(nameFor.mock.calls.length).toBe(callsForOneRow * 2);
    });

    it('still updates a row when it starts and stops playing', async () => {
        const { rerender } = render(<TransmissionLog liveLogs={mockLogs} playingId={null} onPlay={mockOnPlay} onDelete={mockOnDelete} />);
        await waitForInit();
        expect(screen.queryByLabelText('Stop playback')).not.toBeInTheDocument();

        rerender(<TransmissionLog liveLogs={mockLogs} playingId="2" onPlay={mockOnPlay} onDelete={mockOnDelete} />);
        expect(screen.getAllByLabelText('Stop playback')).toHaveLength(1);
        expect(screen.getAllByLabelText('Play recording')).toHaveLength(1);

        rerender(<TransmissionLog liveLogs={mockLogs} playingId={null} onPlay={mockOnPlay} onDelete={mockOnDelete} />);
        expect(screen.queryByLabelText('Stop playback')).not.toBeInTheDocument();
    });

    it('loads older recordings below the live window, page by page', async () => {
        const older = (id: string, alphaTag: string): CallLog =>
            ({ id, frequency: 155, timestamp: '2023-10-26T09:00:00Z', alphaTag, description: '' });
        fetchMock.mockImplementation((url: string) => {
            if (url.includes('cursor=NEXT')) return Promise.resolve({ ok: true, json: async () => ({ items: [older('o2', 'Oldest Page')], nextCursor: null }) });
            if (url.startsWith('/api/transmissions?until=')) return Promise.resolve({ ok: true, json: async () => ({ items: [older('o1', 'Older Page')], nextCursor: 'NEXT' }) });
            return Promise.resolve({ json: async () => [] });
        });

        render(<TransmissionLog liveLogs={mockLogs} playingId={null} onPlay={mockOnPlay} onDelete={mockOnDelete} />);
        await waitForInit();

        fireEvent.click(screen.getByRole('button', { name: 'Load older recordings' }));
        await screen.findByText('Older Page');
        // Anchored just below the oldest live row.
        expect(fetchMock).toHaveBeenCalledWith(
            expect.stringContaining(`until=${encodeURIComponent(mockLogs[1].timestamp)}`),
            expect.anything(),
        );

        fireEvent.click(screen.getByRole('button', { name: 'Load older recordings' }));
        await screen.findByText('Oldest Page');
        // The server said that was the last page.
        expect(screen.queryByRole('button', { name: 'Load older recordings' })).not.toBeInTheDocument();
        expect(screen.getByText('Police Dispatch')).toBeInTheDocument();
    });

    it('asks the server for older tone-outs when the Tone-outs filter is on', async () => {
        fetchMock.mockImplementation(() => Promise.resolve({ ok: true, json: async () => ({ items: [], nextCursor: null }) }));

        render(<TransmissionLog liveLogs={mockLogs} playingId={null} onPlay={mockOnPlay} onDelete={mockOnDelete} />);
        await waitForInit();
        fireEvent.click(screen.getByText('Tone-outs'));
        fireEvent.click(screen.getByRole('button', { name: 'Load older recordings' }));

        await waitFor(() => expect(fetchMock).toHaveBeenCalledWith(expect.stringMatching(/until=.*&tones=true/), expect.anything()));
    });

    it('filters to emergencies locally and asks the server for older ones', async () => {
        fetchMock.mockImplementation(() => Promise.resolve({ ok: true, json: async () => ({ items: [], nextCursor: null }) }));
        const logs: CallLog[] = [{ ...mockLogs[0], detectedTone: 'EMRG' }, { ...mockLogs[1], detectedTone: 'Station 1' }];

        render(<TransmissionLog liveLogs={logs} playingId={null} onPlay={mockOnPlay} onDelete={mockOnDelete} />);
        await waitForInit();

        fireEvent.click(screen.getByText('Emergencies'));
        expect(screen.getByText('Police Dispatch')).toBeInTheDocument();
        expect(screen.queryByText('Fire Dispatch')).not.toBeInTheDocument();

        // An emergency is not a tone-out.
        fireEvent.click(screen.getByText('Tone-outs'));
        expect(screen.queryByText('Police Dispatch')).not.toBeInTheDocument();
        expect(screen.getByText('Fire Dispatch')).toBeInTheDocument();

        fireEvent.click(screen.getByText('Emergencies'));
        fireEvent.click(screen.getByRole('button', { name: 'Load older recordings' }));
        await waitFor(() => expect(fetchMock).toHaveBeenCalledWith(expect.stringMatching(/until=.*&emergencies=true/), expect.anything()));
    });

    it('loads favorites from the paged endpoint, filtered on the server', async () => {
        fetchMock.mockImplementation((url: string) => {
            if (url.startsWith('/api/transmissions?favorites=true')) {
                return Promise.resolve({ ok: true, json: async () => ({ items: [{ ...mockLogs[0], alphaTag: 'Starred One', isFavorite: true }], nextCursor: null }) });
            }
            return Promise.resolve({ json: async () => [] });
        });

        render(<TransmissionLog liveLogs={[]} playingId={null} onPlay={mockOnPlay} onDelete={mockOnDelete} />);
        await waitForInit();
        fireEvent.click(screen.getByRole('tab', { name: /Favorites/ }));
        await screen.findByText('Starred One');

        fireEvent.click(screen.getByText('Tone-outs'));
        await waitFor(() => expect(fetchMock).toHaveBeenCalledWith(
            expect.stringContaining('/api/transmissions?favorites=true&tones=true'), expect.anything()));
    });
});

describe('TransmissionLog dense (Ops layout)', () => {
    const logs: CallLog[] = [
        { id: 'a', frequency: 155.0325, timestamp: '2023-10-27T10:00:00Z', audio_path: 'a.wav', alphaTag: 'County PD', description: '', duration: 4.2,
          sourceID: 1214, targetID: 1, transcription: 'Unit 214, respond to Maple Avenue.' },
        { id: 'b', frequency: 154.43, timestamp: '2023-10-27T09:59:00Z', audio_path: 'b.wav', alphaTag: 'County Fire', description: '', duration: 9,
          detectedTone: 'Station 3', transcription: 'Station 3, structure fire.' },
    ];

    beforeEach(() => {
        vi.clearAllMocks();
        fetchMock.mockResolvedValue({ ok: true, json: async () => [] });
    });

    it('shows each recording on one line with its source, talkgroup, tone and duration', async () => {
        render(<TransmissionLog dense liveLogs={logs} playingId={null} onPlay={vi.fn()} onDelete={vi.fn()} />);
        await waitFor(() => expect(fetchMock).toHaveBeenCalledWith('/api/history/years'));

        expect(screen.getByText('TRANSCRIPT')).toBeInTheDocument();
        const rows = screen.getAllByRole('listitem');
        expect(rows).toHaveLength(2);
        expect(within(rows[0]).getByText('County PD')).toBeInTheDocument();
        expect(within(rows[0]).getByText('1214')).toBeInTheDocument();
        expect(within(rows[0]).getByText('4.2s')).toBeInTheDocument();
        expect(within(rows[1]).getByText('Station 3')).toBeInTheDocument();
        expect(within(rows[1]).getByText(/structure fire/)).toBeInTheDocument();
    });

    it('shows the date and a channel color line on a past recording', async () => {
        render(<TransmissionLog dense liveLogs={logs} playingId={null} onPlay={vi.fn()} onDelete={vi.fn()} />);
        await waitFor(() => expect(fetchMock).toHaveBeenCalledWith('/api/history/years'));

        const row = screen.getAllByRole('listitem')[0];
        expect(within(row).getByText(formatLogTime(logs[0].timestamp))).toHaveTextContent(/\d+\D\d+ \d+:\d+/);
        expect(row.querySelector('[data-channel-line]')).toHaveStyle({ backgroundColor: channelColor('County PD') });
    });

    it('shows the AI summary and keeps the message folded until asked for', async () => {
        const summarized: CallLog = {
            ...logs[1], id: 'c',
            insight: { transmissionId: 'c', analyzedAt: '2023-10-27T10:00:05Z', isIncident: true, callType: 'fire',
                summary: 'Structure fire, smoke showing', address: '42 Orchard Lane' } as CallLog['insight'],
        };
        render(<TransmissionLog dense liveLogs={[summarized, logs[0]]} playingId={null} onPlay={vi.fn()} onDelete={vi.fn()} />);
        const row = screen.getAllByRole('listitem')[0];

        expect(within(row).getByText('Structure fire, smoke showing · 42 Orchard Lane')).toBeInTheDocument();
        expect(within(row).queryByText('Station 3, structure fire.')).not.toBeInTheDocument();

        fireEvent.click(within(row).getByRole('button', { name: 'Show message' }));
        expect(within(row).getByText('Station 3, structure fire.')).toBeInTheDocument();
        expect(within(row).getByRole('button', { name: 'Hide message' })).toHaveAttribute('aria-expanded', 'true');

        // A call without a summary still shows its message, with no toggle.
        const plain = screen.getAllByRole('listitem')[1];
        expect(within(plain).getByText('Unit 214, respond to Maple Avenue.')).toBeInTheDocument();
        expect(within(plain).queryByRole('button', { name: 'Show message' })).not.toBeInTheDocument();
    });

    it('keeps play and delete working', async () => {
        const onPlay = vi.fn();
        const onDelete = vi.fn();
        render(<TransmissionLog dense liveLogs={logs} playingId={null} onPlay={onPlay} onDelete={onDelete} />);
        const row = screen.getAllByRole('listitem')[0];

        fireEvent.click(within(row).getByRole('button', { name: 'Play recording' }));
        expect(onPlay).toHaveBeenCalledWith('a', 'a.wav', 4.2, 'County PD');

        fireEvent.click(within(row).getByRole('button', { name: 'Delete recording' }));
        fireEvent.click(await screen.findByRole('button', { name: 'Delete' }));
        await waitFor(() => expect(onDelete).toHaveBeenCalledWith('a'));
    });

    it('shows Group by incident toggle only when AI mode is enabled and groups shared incidents', async () => {
        localStorage.removeItem('openscanner.groupByIncident');
        const incidentLogs: CallLog[] = [
            {
                ...logs[0],
                id: 'i2',
                timestamp: '2023-10-27T10:02:00Z',
                alphaTag: 'Fireground 1',
                transcription: 'Engine 31 on scene.',
                insight: {
                    transmissionId: 'i2',
                    analyzedAt: '2023-10-27T10:02:01Z',
                    isIncident: true,
                    callType: 'fire',
                    summary: 'Structure fire',
                    address: '42 Orchard Ln',
                    incidentId: 'inc-fire-1',
                },
            },
            {
                ...logs[1],
                id: 'i1',
                timestamp: '2023-10-27T10:00:00Z',
                insight: {
                    transmissionId: 'i1',
                    analyzedAt: '2023-10-27T10:00:01Z',
                    isIncident: true,
                    callType: 'fire',
                    summary: 'Structure fire',
                    address: '42 Orchard Ln',
                    incidentId: 'inc-fire-1',
                },
            },
        ];

        const { rerender } = render(
            <TransmissionLog dense liveLogs={incidentLogs} playingId={null} onPlay={vi.fn()} onDelete={vi.fn()} aiEnabled={false} />,
        );
        await waitFor(() => expect(fetchMock).toHaveBeenCalledWith('/api/history/years'));
        expect(screen.queryByRole('button', { name: 'Group by incident' })).not.toBeInTheDocument();

        rerender(
            <TransmissionLog dense liveLogs={incidentLogs} playingId={null} onPlay={vi.fn()} onDelete={vi.fn()} aiEnabled />,
        );
        const toggle = screen.getByRole('button', { name: 'Group by incident' });
        expect(toggle).toHaveAttribute('aria-pressed', 'false');
        expect(screen.queryByTestId('incident-group-inc-fire-1')).not.toBeInTheDocument();

        fireEvent.click(toggle);
        expect(toggle).toHaveAttribute('aria-pressed', 'true');
        const card = screen.getByTestId('incident-group-inc-fire-1');
        expect(within(card).getByText('2 calls ·', { exact: false })).toBeInTheDocument();
        expect(within(card).getByText('Fireground 1')).toBeInTheDocument();
        expect(within(card).getByText('County Fire')).toBeInTheDocument();
    });

    it('shows only a slice opened from the statistics page, narrowed by a search, until cleared', async () => {
        const mockOnPlay = vi.fn(), mockOnDelete = vi.fn();
        const mockLogs: CallLog[] = [
            { id: '1', frequency: 155, timestamp: '2023-10-27T10:00:00Z', audio_path: 'a1.wav', alphaTag: 'Police Dispatch', description: 'Main Dispatch', duration: 5.5 },
            { id: '2', frequency: 156, timestamp: '2023-10-27T10:05:00Z', audio_path: 'a2.wav', alphaTag: 'Fire Dispatch', description: 'Fireground 1', duration: 3.2 },
        ];
        fetchMock.mockImplementation((url: string) => {
            if (url.startsWith('/api/transmissions?')) {
                return Promise.resolve({ ok: true, json: async () => ({ items: [{ ...mockLogs[1], id: 'tg1', alphaTag: 'Talkgroup call' }], nextCursor: null }) });
            }
            return Promise.resolve({ json: async () => [] });
        });
        const onClearScope = vi.fn();
        const scope = { label: 'Talkgroup 4021 on Fire Dispatch · the last 7 days', channel: 'Fire Dispatch', frequency: 156, talkgroup: 4021, since: '2023-10-20T10:00:00.000Z', until: '2023-10-27T10:00:00.000Z' };
        render(<TransmissionLog liveLogs={mockLogs} playingId={null} onPlay={mockOnPlay} onDelete={mockOnDelete} scope={scope} onClearScope={onClearScope} />);

        expect(await screen.findByText('Talkgroup call')).toBeInTheDocument();
        expect(screen.getByRole('status')).toHaveTextContent('Talkgroup 4021 on Fire Dispatch');
        // The live list is not shown while a slice is.
        expect(screen.queryByText('Police Dispatch')).not.toBeInTheDocument();
        const first = String(fetchMock.mock.calls.find(([u]) => String(u).startsWith('/api/transmissions?'))![0]);
        const qs = new URLSearchParams(first.split('?')[1]);
        expect(qs.get('channel')).toBe('Fire Dispatch');
        expect(qs.get('talkgroup')).toBe('4021');
        expect(qs.get('since')).toBe(scope.since);
        expect(qs.get('until')).toBe(scope.until);

        fireEvent.change(screen.getByPlaceholderText('Search these calls…'), { target: { value: 'engine' } });
        await waitFor(() => expect(fetchMock.mock.calls.some(([u]) => String(u).includes('talkgroup=4021') && String(u).includes('q=engine'))).toBe(true), { timeout: 2000 });

        fireEvent.click(screen.getByRole('button', { name: 'All calls' }));
        expect(onClearScope).toHaveBeenCalled();
    });
});
