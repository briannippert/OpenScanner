import { fireEvent, render, screen } from '@testing-library/react';
import { expect, it, vi } from 'vitest';
import { ThemeProvider } from '@mui/material/styles';
import theme from '../../theme/theme';
import FireToneManager from './FireToneManager';

it('reviews a discovered page without saving until it is named and confirmed', async () => {
    const onSave = vi.fn();
    const candidate = { channelFrequency: 154.19, frequencyA: 517.5, frequencyB: 1232,
        lastHeard: '2026-12-15T04:55:12Z', count: 1 };
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({
        ok: true, json: async () => ({ enabled: true, candidates: [candidate] }),
    }));
    try {
        render(<ThemeProvider theme={theme}><FireToneManager open onClose={vi.fn()} channels={[]}
            tones={[]} onSave={onSave} onDelete={vi.fn()} /></ThemeProvider>);
        fireEvent.click(await screen.findByRole('button', { name: 'Review' }));
        expect(onSave).not.toHaveBeenCalled();
        fireEvent.change(screen.getByLabelText(/Name/), { target: { value: 'Seacoast' } });
        fireEvent.click(screen.getByRole('button', { name: 'Save' }));
        expect(onSave).toHaveBeenCalledWith(expect.objectContaining({
            name: 'Seacoast', channelFrequency: 154.19, frequencyA: 517.5, frequencyB: 1232,
        }));
    } finally {
        vi.unstubAllGlobals();
    }
});
