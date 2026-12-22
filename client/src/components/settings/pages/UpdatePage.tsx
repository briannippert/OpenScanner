import { Typography } from '@mui/material';
import { UpdatePanel } from '../../../lazyDialogs';
import type { UpdateState } from '../../../types';
import { Row, Section } from '../SettingsLayout';

interface Props {
    open: boolean;
    onClose: () => void;
    systemInfo: Record<string, string>;
    setUpdateBusy: (busy: boolean) => void;
    updateLog: string[];
    updateState: UpdateState;
    onSeedUpdate: (lines: string[], state: UpdateState) => void;
}

export default function UpdatePage({ open, onClose, systemInfo, setUpdateBusy, updateLog, updateState, onSeedUpdate }: Props) {
    return (
        <>
            {(systemInfo.Version || systemInfo.Commit) && (
                <Section>
                    {systemInfo.Version && <Row label="Software Version" control={<Typography variant="body2" color="text.secondary">{systemInfo.Version}</Typography>} />}
                    {systemInfo.Commit && (
                        <Row
                            label="Git Commit"
                            control={<Typography variant="body2" color="text.secondary" sx={{ fontFamily: 'monospace', fontSize: '0.75rem' }}>{systemInfo.Commit}</Typography>}
                        />
                    )}
                </Section>
            )}
            <UpdatePanel
                active={open}
                onClose={onClose}
                onBusyChange={setUpdateBusy}
                log={updateLog}
                state={updateState}
                onSeed={onSeedUpdate}
            />
        </>
    );
}
