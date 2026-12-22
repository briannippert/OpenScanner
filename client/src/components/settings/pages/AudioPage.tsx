import { MenuItem, Select } from '@mui/material';
import { Row, Section } from '../SettingsLayout';
import type { SettingsValues } from '../settingsValues';

export default function AudioPage({ settings, handleValueChange }: SettingsValues) {
    return (
        <Section>
            <Row
                label="Stereo layout"
                description="Fast Scan orders channels by frequency. Spread places them across the stereo field. Alternate switches sides with each channel. Split sends the lower half left and the upper half right. Only live audio changes."
                control={
                    <Select
                        size="small"
                        inputProps={{ 'aria-label': 'Stereo layout' }}
                        value={settings['StereoLayout'] || 'spread'}
                        onChange={(e) => handleValueChange('StereoLayout', e.target.value)}
                    >
                        <MenuItem value="spread">Stereo spread</MenuItem>
                        <MenuItem value="alternate">Alternate left/right</MenuItem>
                        <MenuItem value="halves">Split by halves</MenuItem>
                    </Select>
                }
            />
            <Row
                label="NFM noise reduction"
                description="Reduce static on narrowband FM channels. Applies to live audio, new recordings and their transcriptions. Start with Moderate. Aggressive may soften quiet speech."
                control={
                    <Select
                        size="small"
                        inputProps={{ 'aria-label': 'NFM noise reduction' }}
                        value={settings['NfmNoiseReduction'] || 'off'}
                        onChange={(e) => handleValueChange('NfmNoiseReduction', e.target.value)}
                    >
                        <MenuItem value="off">Off</MenuItem>
                        <MenuItem value="light">Light</MenuItem>
                        <MenuItem value="moderate">Moderate</MenuItem>
                        <MenuItem value="aggressive">Aggressive</MenuItem>
                    </Select>
                }
            />
        </Section>
    );
}
