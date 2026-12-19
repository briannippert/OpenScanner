import React, { useState } from 'react';
import {
    Alert, Box, Button, Switch, TextField, ToggleButton, ToggleButtonGroup, Tooltip, Typography,
} from '@mui/material';
import RefreshIcon from '@mui/icons-material/Refresh';
import DeleteOutlineIcon from '@mui/icons-material/DeleteOutline';
import StatusChip from '../common/StatusChip';
import ConfirmDialog from '../common/ConfirmDialog';
import type { AssignmentMode, PlanDevice, Radio, RadiosResponse, ScannerState } from '../../types';
import Disclosure from '../common/Disclosure';
import GainControl from './GainControl';
import NumberField from './NumberField';
import { calibration, GAIN_KEYS, gainsInUse, isOverloaded, lowerGain, planSummary, roleSummary, type GainKey } from '../../lib/radios';
import type { RadioPatch } from '../../hooks/useRadios';

const MONO = '"Roboto Mono", ui-monospace, SFMono-Regular, Menlo, monospace';

const GAIN_LABEL: Record<GainKey, string> = { gainAnalog: 'Analog gain', gainDigital: 'Digital gain', gainMixed: 'Mixed gain' };

/** The SDR's name, saved on blur or Enter. Keyed by the saved name, like NumberField. */
const LabelField: React.FC<{ value: string; onCommit: (v: string) => void }> = ({ value, onCommit }) => {
    const [label, setLabel] = useState(value);
    return (
        <TextField
            size="small"
            value={label}
            inputProps={{ 'aria-label': 'SDR name', maxLength: 64 }}
            onChange={e => setLabel(e.target.value)}
            onBlur={() => { if (label.trim() && label !== value) onCommit(label.trim()); else setLabel(value); }}
            onKeyDown={e => { if (e.key === 'Enter') (e.target as HTMLInputElement).blur(); }}
            sx={{ width: 180 }}
        />
    );
};

const RadioCard: React.FC<{
    radio: Radio;
    planned?: PlanDevice;
    scannerState?: ScannerState;
    single: boolean;
    onUpdate: (patch: RadioPatch) => void;
    onForget: () => void;
}> = ({ radio, planned, scannerState, single, onUpdate, onForget }) => {
    const live = scannerState?.devices?.find(d => d.id === radio.id);
    const measured = calibration(scannerState, radio.ppm, radio.id, single);
    const inUse = gainsInUse(planned);
    const overloaded = radio.attached && radio.enabled && isOverloaded(live?.clippedPercent);
    const lower = Object.fromEntries(inUse.flatMap(key => {
        const gain = lowerGain(radio[key]);
        return gain == null ? [] : [[key, gain]];
    }));
    const lowered = Object.values(lower);
    const gainControl = (key: GainKey, label: string) =>
        <GainControl key={key} label={label} value={radio[key]} onCommit={v => onUpdate({ [key]: v })} />;

    const chip = !radio.attached
        ? { label: 'UNPLUGGED', tone: 'error' as const }
        : !radio.enabled
            ? { label: 'DISABLED', tone: 'muted' as const }
            : live && !live.isHardwareConnected && live.status !== 'IDLE'
                ? { label: 'NO DATA', tone: 'warn' as const }
                : { label: (planned?.role ?? 'Idle') === 'FastScan' ? 'FAST SCAN' : (planned?.role ?? 'Idle').toUpperCase(), tone: planned?.role === 'Idle' || !planned ? 'muted' as const : 'success' as const };

    return (
        <Box
            data-testid={`radio-${radio.id}`}
            sx={{ border: '1px solid', borderColor: 'surface.border', borderRadius: 1.5, p: 1.5, mb: 1.5 }}
        >
            <Box sx={{ display: 'flex', alignItems: 'center', gap: 1.5, flexWrap: 'wrap' }}>
                <LabelField key={radio.label} value={radio.label} onCommit={v => onUpdate({ label: v })} />
                <StatusChip label={chip.label} tone={chip.tone} sx={{ fontSize: 10 }} />
                <Box flexGrow={1} />
                {!radio.attached && (
                    <Button size="small" color="error" startIcon={<DeleteOutlineIcon />} onClick={onForget} aria-label={`Remove ${radio.label}`}>
                        Remove
                    </Button>
                )}
                <Tooltip title={radio.enabled ? 'Stop using this SDR' : 'Use this SDR'}>
                    <Switch
                        checked={radio.enabled}
                        onChange={() => onUpdate({ enabled: !radio.enabled })}
                        inputProps={{ 'aria-label': `Use ${radio.label}` }}
                    />
                </Tooltip>
            </Box>

            <Typography variant="caption" color="text.secondary" component="div" sx={{ mt: 0.5, fontFamily: MONO }}>
                {[radio.product || 'RTL-SDR', radio.serial ? `SN ${radio.serial}` : 'no serial', radio.index != null ? `USB #${radio.index}` : null]
                    .filter(Boolean).join(' · ')}
            </Typography>
            {radio.attached && radio.enabled && (
                <Typography variant="body2" sx={{ mt: 0.5 }}>
                    {roleSummary(planned)}
                </Typography>
            )}

            {overloaded && (
                <Alert severity="warning" sx={{ mt: 1.5 }} action={lowered.length > 0 && (
                    <Button color="inherit" size="small" onClick={() => onUpdate(lower)}>
                        {lowered.length === 1 ? `Set to ${lowered[0]} dB` : 'Lower gain'}
                    </Button>
                )}>
                    <strong>Overloaded: lower the gain.</strong> Strong signals cut off up to {live!.clippedPercent}% of
                    the samples in the last few minutes, which can garble every channel on this SDR.
                    {lowered.length === 0 && ' The gain is already low, so move the antenna or add an attenuator.'}
                </Alert>
            )}

            <Box sx={{ display: 'flex', columnGap: 3, rowGap: 1.5, mt: 1.5, flexWrap: 'wrap', alignItems: 'center' }}>
                {inUse.map(key => gainControl(key, inUse.length === 1 ? 'Gain' : GAIN_LABEL[key]))}
                <NumberField label="PPM" key={`ppm-${radio.ppm}`} value={radio.ppm} min={-500} max={500} onCommit={v => onUpdate({ ppm: v })} />
                {radio.attached && radio.enabled && planned?.role === 'FastScan' && (
                    measured ? (
                        <Tooltip title={`Measured on ${measured.label}: ${measured.offsetHz} Hz across ${measured.samples} samples. Use a known accurate transmitter.`}>
                            <Button size="small" variant="outlined" disabled={measured.ppm === radio.ppm}
                                onClick={() => onUpdate({ ppm: measured.ppm })}>
                                {measured.ppm === radio.ppm ? 'Within 1 ppm' : `Apply ${measured.ppm} ppm`}
                            </Button>
                        </Tooltip>
                    ) : (
                        <Typography variant="caption" color="text.secondary">Waiting for a stable carrier to estimate PPM</Typography>
                    )
                )}
            </Box>

            <Box sx={{ mt: 1 }}>
                <Disclosure title="Advanced">
                    <Typography variant="caption" color="text.secondary">
                        {inUse.length > 0
                            ? 'Not in use now. An SDR has its own gain for carrying analog channels, digital channels, or both, and switches when its channels change.'
                            : 'The gain used depends on whether this SDR carries analog channels, digital channels, or both.'}
                    </Typography>
                    {GAIN_KEYS.filter(key => !inUse.includes(key)).map(key => gainControl(key, GAIN_LABEL[key]))}
                </Disclosure>
            </Box>
        </Box>
    );
};

interface Props {
    radios: RadiosResponse;
    error: string | null;
    scannerState?: ScannerState;
    onSetMode: (mode: AssignmentMode) => void;
    onUpdate: (id: string, patch: RadioPatch) => void;
    onForget: (id: string) => void;
    onRescan: () => void;
}

/**
 * Settings for every SDR dongle: whether channels are divided automatically or by hand, how
 * the current plan covers them, and each dongle's gains and frequency correction.
 */
const RadiosSection: React.FC<Props> = ({ radios, error, scannerState, onSetMode, onUpdate, onForget, onRescan }) => {
    const [forgetTarget, setForgetTarget] = useState<Radio | null>(null);
    const byId = new Map(radios.plan.devices.map(d => [d.deviceId, d]));
    const single = radios.devices.length === 1;

    return (
        <>
            <Box sx={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 2, py: 0.75, flexWrap: 'wrap' }}>
                <Box sx={{ minWidth: 0, flex: '1 1 260px' }}>
                    <Typography variant="body2" fontWeight={600}>Channel assignment</Typography>
                    <Typography variant="caption" color="text.secondary">
                        {radios.mode === 'auto'
                            ? 'Auto divides channels so as many as possible are fast-scanned (heard simultaneously), keeping analog and digital on separate SDRs where that costs nothing.'
                            : 'Manual uses the SDR you pick for each channel in Manage Channels. Channels left on Auto, or pinned to an SDR that is unplugged, are placed automatically.'}
                    </Typography>
                </Box>
                <ToggleButtonGroup
                    size="small"
                    exclusive
                    value={radios.mode}
                    onChange={(_, v: AssignmentMode | null) => { if (v && v !== radios.mode) onSetMode(v); }}
                    aria-label="Channel assignment mode"
                >
                    <ToggleButton value="auto">Auto</ToggleButton>
                    <ToggleButton value="manual">Manual</ToggleButton>
                </ToggleButtonGroup>
            </Box>

            <Box sx={{ display: 'flex', alignItems: 'center', gap: 1, my: 1 }}>
                <Typography variant="body2" color="text.secondary" sx={{ flexGrow: 1 }} data-testid="plan-summary">
                    {planSummary(radios.plan)}
                </Typography>
                <Button size="small" startIcon={<RefreshIcon />} onClick={onRescan}>Rescan</Button>
            </Box>

            {error && <Alert severity="error" sx={{ mb: 1 }}>{error}</Alert>}
            {radios.warnings.map(w => <Alert key={w} severity="warning" sx={{ mb: 1 }}>{w}</Alert>)}

            {radios.devices.map(r => (
                <RadioCard
                    key={r.id}
                    radio={r}
                    planned={byId.get(r.id)}
                    scannerState={scannerState}
                    single={single}
                    onUpdate={patch => onUpdate(r.id, patch)}
                    onForget={() => setForgetTarget(r)}
                />
            ))}

            <ConfirmDialog
                open={!!forgetTarget}
                title="Remove unplugged SDR?"
                confirmLabel="Remove SDR"
                onCancel={() => setForgetTarget(null)}
                onConfirm={() => {
                    if (forgetTarget) onForget(forgetTarget.id);
                    setForgetTarget(null);
                }}
            >
                This removes <strong>{forgetTarget?.label}</strong> and clears channels pinned to it. If it is plugged in again, it will appear as a new SDR.
            </ConfirmDialog>

            <Typography variant="caption" color="text.secondary" component="div">
                Start with Automatic gain. Use Manual if an SDR is overloaded, or to bring up weak
                signals. Digital channels usually want less gain than analog ones. PPM corrects the
                dongle&apos;s crystal error; each dongle has its own.
            </Typography>
        </>
    );
};

export default RadiosSection;
