import { Button, MenuItem, Select, TextField } from '@mui/material';
import { TEN_CODE_STATE_SETTING } from '../../../hooks/useTenCodes';
import { US_STATES } from '../../../lib/tenCodes';
import { Row, Section } from '../SettingsLayout';
import type { SettingsValues } from '../settingsValues';

export default function CallsPage({ settings, handleValueChange, onOpenTenCodes }: SettingsValues & { onOpenTenCodes?: () => void }) {
    return (
        <Section>
            <Row
                label="Default 10-code state"
                description="Point at a 10-code in a transcript to see its meaning. A channel uses the codes of its own state; this one applies to channels without a state."
                control={
                    <Select
                        size="small"
                        displayEmpty
                        inputProps={{ 'aria-label': 'Default 10-code state' }}
                        value={settings[TEN_CODE_STATE_SETTING] ?? ''}
                        onChange={(e) => handleValueChange(TEN_CODE_STATE_SETTING, e.target.value)}
                    >
                        <MenuItem value="">None (common codes)</MenuItem>
                        {Object.entries(US_STATES).map(([code, name]) => <MenuItem key={code} value={code}>{name}</MenuItem>)}
                    </Select>
                }
            />
            <Row
                label="Calls in the list"
                description="How many recent calls the call list keeps before you load older ones. More rows make the page slower on a phone or a Pi. Applies when the page is next loaded. Default 100."
                control={
                    <TextField
                        type="number"
                        size="small"
                        variant="outlined"
                        style={{ width: '90px', minWidth: '90px' }}
                        value={settings['CallListLength'] || ''}
                        placeholder="100"
                        inputProps={{ min: 25, max: 500, 'aria-label': 'Calls in the list' }}
                        onChange={(e) => handleValueChange('CallListLength', e.target.value, true)}
                    />
                }
            />
            {onOpenTenCodes && (
                <Row
                    label="10-code meanings"
                    description="Correct, add or hide codes for each state."
                    control={<Button size="small" variant="outlined" aria-label="Edit 10-codes" onClick={onOpenTenCodes}>Edit</Button>}
                />
            )}
            <Row
                label="PowerDMS department"
                description="Links each day in the history to your department's public daily log. Enter the name in its PowerDMS address, or leave blank."
                control={
                    <TextField
                        size="small"
                        variant="outlined"
                        placeholder="e.g. mytown-pd"
                        style={{ width: '180px' }}
                        inputProps={{ 'aria-label': 'PowerDMS department' }}
                        value={settings['PowerDmsDepartment'] || ''}
                        onChange={(e) => handleValueChange('PowerDmsDepartment', e.target.value, true)}
                    />
                }
            />
        </Section>
    );
}
