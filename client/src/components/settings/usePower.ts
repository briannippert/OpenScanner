import { useCallback, useState } from 'react';
import { apiFetch, apiJson } from '../common/apiBase';

/** GET /api/system/power: whether this server may reboot the host, and how long it has been up. */
interface PowerStatus {
    canReboot: boolean;
    reason?: string | null;
    rebootPending: boolean;
    /** Seconds since the host booted. */
    uptimeSeconds?: number;
}

/** Whether the host can be rebooted, and rebooting it after a confirmation. */
export function usePower() {
    // undefined while loading, null when the server doesn't say (an older server).
    const [power, setPower] = useState<PowerStatus | null | undefined>(undefined);
    // When the host booted (ms), worked out from the uptime it reported; null if unknown.
    const [bootedAt, setBootedAt] = useState<number | null>(null);
    const [confirmReboot, setConfirmReboot] = useState(false);
    const [rebooting, setRebooting] = useState(false);
    const [rebootError, setRebootError] = useState('');

    const fetchPower = useCallback(() => {
        setPower(undefined);
        void apiJson<PowerStatus>('/api/system/power').then(p => {
            setPower(p ?? null);
            setBootedAt(p?.uptimeSeconds != null ? Date.now() - p.uptimeSeconds * 1000 : null);
        });
    }, []);

    // The server waits a moment before rebooting so this reply gets back; the connection
    // overlay then covers the page until the Pi is back up.
    const handleReboot = async () => {
        setRebooting(true);
        setRebootError('');
        try {
            const res = await apiFetch('/api/system/reboot', { method: 'POST' });
            if (res.ok) {
                setConfirmReboot(false);
                setPower(p => (p ? { ...p, rebootPending: true } : p));
                return;
            }
            const body = await res.json().catch(() => null) as { message?: string } | null;
            setRebootError(body?.message || 'The server refused to reboot.');
        } catch {
            setRebootError('Could not reach the server.');
        } finally {
            setRebooting(false);
        }
    };

    return { power, bootedAt, fetchPower, confirmReboot, setConfirmReboot, rebooting, rebootError, setRebootError, handleReboot };
}

export type Power = ReturnType<typeof usePower>;
