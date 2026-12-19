import { render, screen } from '@testing-library/react';
import { expect, it } from 'vitest';
import type { ScannerState } from '../../types';
import NowReceiving from './NowReceiving';

it('shows every call on a trunked system, with the frequency of the first', () => {
  const call = { isActive: true, isRecording: true, signalStrength: -30 };
  const state = {
    status: 'SCANNING', signalStrength: 0,
    parallelChannels: [{
      channel: { id: 1, frequency: 851.5, alphaTag: 'County', mode: 'P25', p25Trunking: true },
      isActive: true, isRecording: true, signalStrength: -30, sourceID: 9, targetID: 100,
      trunk: {
        isReceiving: true, followed: 3, missed: 0, outsideFrequencies: [],
        calls: [
          { ...call, frequency: 852, talkgroupId: 100, sourceId: 9 },
          { ...call, frequency: 853, talkgroupId: 300, isActive: false },
          { ...call, frequency: 851.2, talkgroupId: 200 },
        ],
      },
    }],
  } as unknown as ScannerState;
  render(<NowReceiving state={state} analyser={undefined} manualHold={undefined} channelCount={1} variant="strip"
    nameFor={(kind, value) => (kind === 'TG' && value === 200 ? 'Fire Dispatch' : undefined)} onSkip={() => {}} onHold={() => {}} />);
  const shown = screen.getByTestId('now-receiving');
  expect(shown).toHaveTextContent('County');
  expect(shown).toHaveTextContent('852.0000');
  expect(shown).toHaveTextContent('TG 100');
  expect(shown).toHaveTextContent('ALSO TG Fire Dispatch');
  expect(shown).not.toHaveTextContent('300');
});
