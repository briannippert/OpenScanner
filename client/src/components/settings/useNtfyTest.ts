import { useState } from 'react';
import { apiFetch } from '../common/apiBase';

export type TestStatus = { status: 'idle' | 'testing' | 'ok' | 'error'; message: string };

/** The "Send test" button of the Notifications page. */
export function useNtfyTest() {
    const [ntfyTest, setNtfyTest] = useState<TestStatus>({ status: 'idle', message: '' });

    const sendNtfyTest = async () => {
        setNtfyTest({ status: 'testing', message: 'Sending…' });
        try {
            const res = await apiFetch('/api/settings/ntfy/test', { method: 'POST' });
            const data = await res.json();
            setNtfyTest(res.ok && data.ok
                ? { status: 'ok', message: data.message || 'Sent' }
                : { status: 'error', message: data.message || 'Send failed' });
        } catch {
            setNtfyTest({ status: 'error', message: 'Send failed' });
        }
    };

    return { ntfyTest, sendNtfyTest };
}
