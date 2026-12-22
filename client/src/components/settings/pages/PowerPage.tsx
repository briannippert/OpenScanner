import { useEffect, useState } from 'react';
import { Button, Typography } from '@mui/material';
import RestartAltIcon from '@mui/icons-material/RestartAlt';
import { formatDuration } from '../../../lib/stats';
import { Row, Section } from '../SettingsLayout';
import type { Power } from '../usePower';

const BOOT_TIME_FORMAT: Intl.DateTimeFormatOptions = { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' };

// The host's uptime, counted on from when the power status was fetched. Its own component,
// so the ticking re-renders only this row.
const UptimeRow = ({ bootedAt }: { bootedAt: number }) => {
    const [now, setNow] = useState(() => Date.now());
    useEffect(() => {
        const id = setInterval(() => setNow(Date.now()), 30_000);
        return () => clearInterval(id);
    }, []);
    return (
        <Row
            label="Uptime"
            description={`Running since ${new Date(bootedAt).toLocaleString(undefined, BOOT_TIME_FORMAT)}, the last time the device started.`}
            control={<Typography variant="body2" sx={{ fontFamily: 'monospace', fontWeight: 600 }}>{formatDuration((now - bootedAt) / 1000)}</Typography>}
        />
    );
};

export default function PowerPage({ power: { power, bootedAt, setRebootError, setConfirmReboot } }: { power: Power }) {
    return (
        <Section>
            {bootedAt != null && <UptimeRow bootedAt={bootedAt} />}
            <Row
                label="Reboot"
                description={
                    power === undefined
                        ? 'Checking whether this device can be rebooted…'
                        : power?.rebootPending
                        ? 'Rebooting… The page reconnects once it is back up, usually within a minute or two.'
                        : power?.canReboot
                            ? 'Restart the whole device. Scanning and live audio stop until it is back up.'
                            : (power?.reason || 'Rebooting is not available on this server.')
                }
                control={
                    <Button
                        size="small"
                        variant="outlined"
                        color="warning"
                        startIcon={<RestartAltIcon />}
                        onClick={() => { setRebootError(''); setConfirmReboot(true); }}
                        disabled={!power?.canReboot || power.rebootPending}
                        sx={{ whiteSpace: 'nowrap', flexShrink: 0 }}
                    >
                        Reboot
                    </Button>
                }
            />
        </Section>
    );
}
