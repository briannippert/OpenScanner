import { Button } from '@mui/material';
import MonitorIcon from '@mui/icons-material/Monitor';
import { SystemDebugPanel } from '../../../lazyDialogs';
import { Row, Section } from '../SettingsLayout';

interface Props {
    open: boolean;
    onOpenData?: (protocol: 'P25' | 'DMR') => void;
    onOpenRfDebug?: () => void;
    onDownloadSupport?: () => void;
}

export default function DiagnosticsPage({ open, onOpenData, onOpenRfDebug, onDownloadSupport }: Props) {
    return (
        <>
            {onOpenData && (
                <Section>
                    {(['P25', 'DMR'] as const).map(protocol => (
                        <Row key={protocol} label={protocol + ' Data'}
                            description={protocol === 'P25'
                                ? 'Packet reports, text, decoder errors and GPS fixes.'
                                : 'Packet headers, responses and reported GPS positions.'}
                            control={
                                <Button size="small" variant="outlined" aria-label={'Open ' + protocol + ' Data'}
                                    onClick={() => onOpenData(protocol)}>Open</Button>
                            }
                        />
                    ))}
                </Section>
            )}
            {onOpenRfDebug && (
                <Section>
                    <Row
                        label="RF Spectrum Debug"
                        description="Live waterfall of the raw RF around a frequency. Scanning and decoding pause while it is open."
                        control={
                            <Button size="small" variant="outlined" startIcon={<MonitorIcon />} onClick={onOpenRfDebug} sx={{ whiteSpace: 'nowrap', flexShrink: 0 }}>
                                Open
                            </Button>
                        }
                    />
                </Section>
            )}
            {onDownloadSupport && <SystemDebugPanel active={open} onDownloadSupport={onDownloadSupport} />}
        </>
    );
}
