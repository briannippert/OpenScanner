import { Box, Button, Switch, TextField } from '@mui/material';
import { Row, Section } from '../SettingsLayout';
import type { SettingsValues } from '../settingsValues';
import type { useNtfyTest } from '../useNtfyTest';

export default function NotificationsPage({ settings, handleToggle, handleValueChange, ntfyTest, sendNtfyTest }: SettingsValues & ReturnType<typeof useNtfyTest>) {
    return (
        <Section>
            <Row
                label="Push tone-outs via ntfy"
                description="Send a phone notification for each fire tone-out, with the dispatch transcript as the message."
                control={
                    <Switch
                        checked={settings['NtfyEnabled'] === 'true'}
                        onChange={() => handleToggle('NtfyEnabled', settings['NtfyEnabled'] || 'false')}
                    />
                }
            />
            <Row
                label="Server URL"
                description="Leave blank to use the public ntfy.sh server."
                control={
                    <TextField
                        size="small"
                        variant="outlined"
                        placeholder="https://ntfy.sh"
                        style={{ width: '240px' }}
                        value={settings['NtfyServerUrl'] || ''}
                        onChange={(e) => handleValueChange('NtfyServerUrl', e.target.value, true)}
                    />
                }
            />
            <Row
                label="Topic"
                description="Subscribe to this topic in the ntfy app. ntfy.sh topics are public, so pick a hard-to-guess name."
                control={
                    <TextField
                        size="small"
                        variant="outlined"
                        placeholder="e.g. station1-tones-x7q2"
                        style={{ width: '240px' }}
                        value={settings['NtfyTopic'] || ''}
                        onChange={(e) => handleValueChange('NtfyTopic', e.target.value, true)}
                    />
                }
            />
            <Row
                label="OpenScanner Address"
                description="Tapping a notification opens its call at this address, so your phone must be able to reach it. Leave blank for no link."
                control={
                    <Box sx={{ display: 'flex', gap: 1, alignItems: 'center' }}>
                        <TextField
                            size="small"
                            variant="outlined"
                            placeholder="http://scanner.local"
                            style={{ width: '200px' }}
                            value={settings['NtfyClickUrl'] || ''}
                            onChange={(e) => handleValueChange('NtfyClickUrl', e.target.value, true)}
                        />
                        <Button
                            size="small"
                            variant="outlined"
                            onClick={() => handleValueChange('NtfyClickUrl', window.location.origin)}
                            disabled={settings['NtfyClickUrl'] === window.location.origin}
                        >
                            Use current
                        </Button>
                    </Box>
                }
            />
            <Row
                label="Access Token"
                description={
                    ntfyTest.status === 'ok' ? `✓ ${ntfyTest.message}`
                    : ntfyTest.status === 'error' ? `✗ ${ntfyTest.message}`
                    : 'Optional, for protected topics or self-hosted servers.'
                }
                control={
                    <Box sx={{ display: 'flex', gap: 1, alignItems: 'center' }}>
                        <TextField
                            size="small"
                            variant="outlined"
                            type="password"
                            placeholder="tk_…"
                            style={{ width: '160px' }}
                            value={settings['NtfyToken'] || ''}
                            onChange={(e) => handleValueChange('NtfyToken', e.target.value, true)}
                        />
                        <Button
                            size="small"
                            variant="outlined"
                            onClick={sendNtfyTest}
                            disabled={!settings['NtfyTopic'] || ntfyTest.status === 'testing'}
                        >
                            {ntfyTest.status === 'testing' ? '…' : 'Send test'}
                        </Button>
                    </Box>
                }
            />
        </Section>
    );
}
