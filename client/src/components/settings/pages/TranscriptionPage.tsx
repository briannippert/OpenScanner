import { Alert, Box, Button, IconButton, LinearProgress, MenuItem, Select, Switch, TextField } from '@mui/material';
import DeleteIcon from '@mui/icons-material/Delete';
import NumberField from '../NumberField';
import { Row, Section } from '../SettingsLayout';
import type { SettingsValues } from '../settingsValues';
import type { TestStatus } from '../useNtfyTest';
import { EXTRA_SERVERS_KEY, type TranscriptionSettings } from '../useTranscriptionSettings';

// Whisper models offered in the UI. Larger = more accurate but slower on a Pi.
const TRANSCRIPTION_MODELS: { value: string; label: string }[] = [
    { value: 'large-v3-turbo-q5_0', label: 'Large v3 Turbo (q5) — most accurate, recommended' },
    { value: 'large-v3-turbo', label: 'Large v3 Turbo — most accurate, larger' },
    { value: 'medium.en', label: 'Medium (English) — accurate' },
    { value: 'small.en', label: 'Small (English) — balanced' },
    { value: 'base.en', label: 'Base (English) — fast' },
    { value: 'tiny.en', label: 'Tiny (English) — fastest' },
];

// Format the raw TranscriptionModelStatus setting: "ready:small.en", "downloading:small.en",
// "fallback:small.en: message" (another model is in use) or "error:small.en: message"
// (nothing is transcribed). A problem is shown as an alert rather than in the status text.
const parseModelStatus = (raw?: string): { text: string; problem?: { severity: 'warning' | 'error'; message: string } } => {
    if (!raw) return { text: '' };
    if (raw.startsWith('downloading')) {
        const m = raw.split(':')[1];
        return { text: `Downloading${m ? ` ${m}` : ''}…` };
    }
    if (raw.startsWith('ready')) return { text: 'Ready' };
    const problem = /^(fallback|error):(?:[\w.-]+:)?\s*(.*)$/s.exec(raw);
    if (problem) {
        return { text: 'Download failed', problem: { severity: problem[1] === 'error' ? 'error' : 'warning', message: problem[2] } };
    }
    return { text: raw };
};

// Define known settings with friendly names
const knownSettings: { key: string; label: string; description: string }[] = [
    { 
        key: 'EnableTranscription', 
        label: 'AI Transcription', 
        description: 'Enable Whisper AI to transcribe audio. High CPU usage on Pi.' 
    }
];

const healthText = ({ status, message }: TestStatus) =>
    status === 'ok' ? `✓ ${message}` : status === 'error' ? `✗ ${message}` : undefined;

interface ServerFieldProps {
    label: string;
    url: string;
    health: TestStatus;
    onChange: (url: string) => void;
    onTest: () => void;
    onRemove?: () => void;
    removeLabel?: string;
}

/** An AI server's address with a Test button. */
function ServerField({ label, url, health, onChange, onTest, onRemove, removeLabel }: ServerFieldProps) {
    return (
        <Box sx={{ display: 'flex', gap: 1, alignItems: 'center' }}>
            <TextField
                size="small"
                variant="outlined"
                placeholder="http://192.168.1.100:8090"
                sx={{ width: 240, minWidth: 0, flexShrink: 1 }}
                value={url}
                slotProps={{ htmlInput: { 'aria-label': label } }}
                onChange={(e) => onChange(e.target.value)}
            />
            <Button size="small" variant="outlined" onClick={onTest} disabled={!url || health.status === 'testing'}>
                {health.status === 'testing' ? '…' : 'Test'}
            </Button>
            {onRemove && (
                <IconButton size="small" aria-label={removeLabel} onClick={onRemove}>
                    <DeleteIcon fontSize="small" />
                </IconButton>
            )}
        </Box>
    );
}

interface Props extends SettingsValues {
    transcription: TranscriptionSettings;
    systemInfo: Record<string, string>;
}

export default function TranscriptionPage({ settings, handleToggle, handleValueChange, transcription, systemInfo }: Props) {
    const {
        backend, remoteUrl, modelStatus, modelFailed, remoteModels, extraUrls, lacksModel, healthOf, testRemoteServer,
        aiSupported, aiEnabled, aiBackfill, aiBackfillRange, setAiBackfillRange, controlAiBackfill,
    } = transcription;
    const saveExtras = (urls: string[], typed = false) => handleValueChange(EXTRA_SERVERS_KEY, JSON.stringify(urls), typed);
    return (
        <Section>
            {knownSettings.map((setting) => (
                <Row
                    key={setting.key}
                    label={setting.label}
                    description={setting.description}
                    control={
                        <Switch
                            checked={settings[setting.key] === 'true'}
                            onChange={() => handleToggle(setting.key, settings[setting.key] || 'false')}
                        />
                    }
                />
            ))}
            {settings['EnableTranscription'] === 'true' && (
                <>
                    <Row
                        label="Backend"
                        description="Transcribe on this device, or offload to one or more remote AI servers."
                        control={
                            <Select
                                size="small"
                                variant="outlined"
                                style={{ minWidth: 160 }}
                                value={backend}
                                onChange={(e) => handleValueChange('TranscriptionBackend', e.target.value)}
                            >
                                <MenuItem value="local">Local (this device)</MenuItem>
                                <MenuItem value="remote">Remote server</MenuItem>
                            </Select>
                        }
                    />
                    {backend === 'local' ? (
                        <>
                            {modelFailed && (
                                <Alert severity={parseModelStatus(modelStatus).problem?.severity} sx={{ my: 1 }}>
                                    {parseModelStatus(modelStatus).problem?.message}
                                </Alert>
                            )}
                            <Row
                                label="Model"
                                description={(() => {
                                    const s = parseModelStatus(modelStatus);
                                    return s.text
                                        ? `Larger models are more accurate but slower on a Pi. Status: ${s.text}`
                                        : 'Larger models are more accurate but slower on a Pi. Downloaded automatically when changed.';
                                })()}
                                control={
                                    <Select
                                        size="small"
                                        variant="outlined"
                                        style={{ minWidth: 260, maxWidth: '100%' }}
                                        value={settings['TranscriptionModel'] || 'large-v3-turbo-q5_0'}
                                        onChange={(e) => handleValueChange('TranscriptionModel', e.target.value)}
                                    >
                                        {TRANSCRIPTION_MODELS.map((m) => (
                                            <MenuItem key={m.value} value={m.value}>{m.label}</MenuItem>
                                        ))}
                                    </Select>
                                }
                            />
                            <Row
                                label="Transcription Threads"
                                description={`Number of recordings transcribed at once. With a large model, 1 is recommended (each run already uses all cores). CPU cores: ${systemInfo.CpuCores || 'Unknown'}`}
                                control={
                                    <TextField
                                        type="number"
                                        size="small"
                                        variant="outlined"
                                        style={{ width: '80px', minWidth: '80px' }}
                                        value={settings['TranscriptionThreads'] || ''}
                                        inputProps={{ min: 1, max: 32 }}
                                        onChange={(e) => handleValueChange('TranscriptionThreads', e.target.value, true)}
                                    />
                                }
                            />
                            <Row
                                label="Transcription Timeout"
                                description="Give up on a call that takes longer than this to transcribe. Raise it if long calls on a slow device get no transcript. 30 to 3600, default 600."
                                control={
                                    <NumberField
                                        key={settings['TranscriptionTimeoutSeconds']}
                                        label="Seconds"
                                        ariaLabel="Transcription timeout in seconds"
                                        value={Number(settings['TranscriptionTimeoutSeconds']) || 600}
                                        min={30}
                                        max={3600}
                                        step={30}
                                        onCommit={v => handleValueChange('TranscriptionTimeoutSeconds', String(Math.round(v)))}
                                    />
                                }
                            />
                        </>
                    ) : (
                        <>
                            <Row
                                label="Main server URL"
                                description={healthText(healthOf(remoteUrl)) ?? 'Address of the AI server, e.g. http://192.168.1.100:8090'}
                                control={
                                    <ServerField
                                        label="Main server URL"
                                        url={remoteUrl}
                                        health={healthOf(remoteUrl)}
                                        onChange={(url) => handleValueChange('RemoteTranscriptionUrl', url, true)}
                                        onTest={() => testRemoteServer(remoteUrl)}
                                    />
                                }
                            />
                            <Row
                                label="Extra AI servers"
                                description="Take turns with the calls the main server is too busy for, and take over when it is down."
                                control={
                                    <Button size="small" variant="outlined" onClick={() => saveExtras([...extraUrls, ''])}>
                                        Add server
                                    </Button>
                                }
                            />
                            {extraUrls.map((url, i) => (
                                <Row
                                    key={i}
                                    label={`Extra server ${i + 1}`}
                                    description={lacksModel(url)
                                        ? `✗ The model ${settings['RemoteTranscriptionModel']} is not installed on this server, so it cannot transcribe.`
                                        : healthText(healthOf(url))}
                                    control={
                                        <ServerField
                                            label={`Extra server ${i + 1} URL`}
                                            url={url}
                                            health={healthOf(url)}
                                            onChange={(next) => saveExtras(extraUrls.map((u, j) => (j === i ? next : u)), true)}
                                            onTest={() => testRemoteServer(url)}
                                            onRemove={() => saveExtras(extraUrls.filter((_, j) => j !== i))}
                                            removeLabel={`Remove extra server ${i + 1}`}
                                        />
                                    }
                                />
                            ))}
                            <Row
                                label="Model"
                                description={
                                    remoteModels.length > 0
                                        ? 'Models installed on the main server. Extra servers use the same model.'
                                        : 'Enter a reachable server URL to load its available models.'
                                }
                                control={
                                    <Select
                                        size="small"
                                        variant="outlined"
                                        displayEmpty
                                        style={{ minWidth: 260, maxWidth: '100%' }}
                                        value={settings['RemoteTranscriptionModel'] || ''}
                                        onChange={(e) => handleValueChange('RemoteTranscriptionModel', e.target.value)}
                                        disabled={remoteModels.length === 0}
                                    >
                                        <MenuItem value="" disabled>
                                            {remoteModels.length === 0 ? 'No models loaded' : 'Select a model'}
                                        </MenuItem>
                                        {remoteModels.map((m) => (
                                            <MenuItem key={m.id} value={m.id}>{m.label}</MenuItem>
                                        ))}
                                    </Select>
                                }
                            />
                            <Row
                                label="Transcription Timeout"
                                description="Give up on a call when the remote server takes longer than this to answer. 30 to 3600, default 120."
                                control={
                                    <NumberField
                                        key={settings['RemoteTranscriptionTimeoutSeconds']}
                                        label="Seconds"
                                        ariaLabel="Transcription timeout in seconds"
                                        value={Number(settings['RemoteTranscriptionTimeoutSeconds']) || 120}
                                        min={30}
                                        max={3600}
                                        step={30}
                                        onCommit={v => handleValueChange('RemoteTranscriptionTimeoutSeconds', String(Math.round(v)))}
                                    />
                                }
                            />
                            {aiSupported && (
                                <>
                                    <Row
                                        label="AI call analysis"
                                        description="Send each transcript to the remote server to pick out the call type, a summary and the incident location. Powers the live call map."
                                        control={
                                            <Switch
                                                checked={aiEnabled}
                                                inputProps={{ 'aria-label': 'AI call analysis' }}
                                                onChange={() => handleToggle('AiFeaturesEnabled', settings['AiFeaturesEnabled'] || 'false')}
                                            />
                                        }
                                    />
                                    {aiEnabled && (<>
                                        <Row
                                            label="History calls"
                                            description="Earlier calls on the channel sent with each call, so the AI can tell a follow-up from a new incident. More calls help it link them but make each answer slower. Never more than the AI server's own limit (History calls on its LLM page). Default 10."
                                            control={
                                                <TextField
                                                    type="number"
                                                    size="small"
                                                    variant="outlined"
                                                    style={{ width: '80px', minWidth: '80px' }}
                                                    value={settings['AiHistoryCalls'] || ''}
                                                    placeholder="10"
                                                    inputProps={{ min: 1, max: 50, 'aria-label': 'History calls' }}
                                                    onChange={(e) => handleValueChange('AiHistoryCalls', e.target.value, true)}
                                                />
                                            }
                                        />
                                        <Row
                                            label="Analyze history"
                                            description={
                                                aiBackfill?.running
                                                    ? `Analyzing ${aiBackfill.processed} / ${aiBackfill.total}…`
                                                    : aiBackfill?.message || 'Analyze calls transcribed before AI analysis was on, so they appear on the map.'
                                            }
                                            control={
                                                <Box sx={{ display: 'flex', gap: 1, alignItems: 'center' }}>
                                                    <Select
                                                        size="small"
                                                        variant="outlined"
                                                        value={aiBackfillRange}
                                                        disabled={aiBackfill?.running}
                                                        inputProps={{ 'aria-label': 'History range to analyze' }}
                                                        onChange={(e) => setAiBackfillRange(e.target.value)}
                                                    >
                                                        <MenuItem value="1">Last day</MenuItem>
                                                        <MenuItem value="2">Last 2 days</MenuItem>
                                                        <MenuItem value="7">Last week</MenuItem>
                                                        <MenuItem value="30">Last 30 days</MenuItem>
                                                        <MenuItem value="all">All history</MenuItem>
                                                    </Select>
                                                    <Button
                                                        size="small"
                                                        variant="outlined"
                                                        color={aiBackfill?.running ? 'inherit' : 'primary'}
                                                        onClick={() => controlAiBackfill(aiBackfill?.running ? 'stop' : 'start')}
                                                    >
                                                        {aiBackfill?.running ? 'Stop' : 'Start'}
                                                    </Button>
                                                </Box>
                                            }
                                        />
                                    </>)}
                                    {aiBackfill?.running && aiBackfill.total > 0 && (
                                        <LinearProgress variant="determinate" value={(aiBackfill.processed / aiBackfill.total) * 100} sx={{ mb: 1 }} />
                                    )}
                                </>
                            )}
                        </>
                    )}
                </>
            )}
        </Section>
    );
}
