import { Switch } from '@mui/material';
import ViewQuiltIcon from '@mui/icons-material/ViewQuilt';
import ViewAgendaIcon from '@mui/icons-material/ViewAgenda';
import SegmentedControl from '../../common/SegmentedControl';
import { useDashboardLayout, type DashboardLayout } from '../../../hooks/useDashboardLayout';
import { useHideIncompleteRadioIds } from '../../../hooks/useRadioIdVisibility';
import { Row, Section } from '../SettingsLayout';

export default function DisplayPage() {
    const [dashboardLayout, setDashboardLayout] = useDashboardLayout();
    const [hideIncompleteRadioIds, setHideIncompleteRadioIds] = useHideIncompleteRadioIds();
    return (
        <Section>
            <Row
                label="Dashboard layout"
                description="Ops packs channels, the call log, tone-outs and today's activity onto one screen. Classic is the original layout. Saved for this browser only."
                control={
                    <SegmentedControl<DashboardLayout>
                        aria-label="Dashboard layout"
                        size="small"
                        segments={[
                            { value: 'ops', label: 'Ops', icon: <ViewQuiltIcon /> },
                            { value: 'classic', label: 'Classic', icon: <ViewAgendaIcon /> },
                        ]}
                        value={dashboardLayout}
                        onChange={setDashboardLayout}
                    />
                }
            />
            <Row
                label="Hide incomplete radio ID trails"
                description="In call conversations, show the participant trail only when every radio has an alias. Saved for this browser only."
                control={<Switch checked={hideIncompleteRadioIds} onChange={(_, checked) => setHideIncompleteRadioIds(checked)} inputProps={{ 'aria-label': 'Hide incomplete radio ID trails' }} />}
            />
        </Section>
    );
}
