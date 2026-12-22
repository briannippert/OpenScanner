import { Box, Button, TextField } from '@mui/material';
import { calibration } from '../../../lib/radios';
import type { useRadios } from '../../../hooks/useRadios';
import type { ScannerState } from '../../../types';
import GainControl from '../GainControl';
import RadiosSection from '../RadiosSection';
import { Row, Section } from '../SettingsLayout';

interface Props {
    settings: Record<string, string>;
    sdrs: ReturnType<typeof useRadios>;
    /** Live scanner state, for the measured frequency offset shown beside the PPM setting. */
    scannerState?: ScannerState;
    handleSdrChange: (key: 'SdrGain' | 'SdrPpm', raw: string, typed?: boolean) => void;
}

export default function RadiosPage({ settings, sdrs, scannerState, handleSdrChange }: Props) {
    const currentPpm = parseFloat(settings['SdrPpm'] ?? '') || 0;

    const measured = calibration(scannerState, currentPpm);

    return (
        <>
            {sdrs.radios && sdrs.radios.devices.length > 0 ? (
                <Section>
                    <RadiosSection
                        radios={sdrs.radios}
                        error={sdrs.error}
                        scannerState={scannerState}
                        onSetMode={sdrs.setMode}
                        onUpdate={sdrs.updateRadio}
                        onForget={sdrs.forgetRadio}
                        onRescan={sdrs.rescan}
                    />
                </Section>
            ) : (
            // No dongle has been listed (none plugged in, or rtl_test is missing):
            // the scanner runs on the default device with these global settings.
            <Section>
                <Row
                    label="Tuner Gain"
                    description="Start with Automatic. Use Manual to bring up weak signals, or to turn the gain down if a strong transmitter nearby overloads the SDR."
                    control={
                        <GainControl label="Tuner gain" hideLabel max={50}
                            value={parseFloat(settings['SdrGain'] ?? '') || 0}
                            onCommit={gain => handleSdrChange('SdrGain', String(gain), false)} />
                    }
                />
                <Row
                    label="Frequency Correction"
                    description={
                        measured
                            ? `Measured on ${measured.label}: ${(measured.offsetHz / 1000).toFixed(2)} kHz off, about ${String(measured.ppm)} ppm. Apply only for a known accurate transmitter.`
                            : 'Crystal error in ppm. Dongles without a TCXO are commonly 20–60 ppm off, which at VHF is several kHz — enough to push a narrowband channel out of the passband and break digital decoding. A suggestion appears after enough stable FastScan readings.'
                    }
                    control={
                        <Box sx={{ display: 'flex', gap: 1, alignItems: 'center' }}>
                            {measured && (
                                <Button
                                    size="small"
                                    variant="outlined"
                                    onClick={() => handleSdrChange('SdrPpm', String(measured.ppm), false)}
                                >
                                    Apply
                                </Button>
                            )}
                            <TextField
                                type="number"
                                size="small"
                                variant="outlined"
                                style={{ width: '90px', minWidth: '90px' }}
                                value={settings['SdrPpm'] ?? ''}
                                placeholder="0"
                                inputProps={{ min: -200, max: 200, step: 0.1 }}
                                onChange={(e) => handleSdrChange('SdrPpm', e.target.value)}
                            />
                        </Box>
                    }
                />
            </Section>
            )}
        </>
    );
}
