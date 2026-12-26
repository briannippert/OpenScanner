import { Switch } from '@mui/material';
import ViewQuiltIcon from '@mui/icons-material/ViewQuilt';
import ViewAgendaIcon from '@mui/icons-material/ViewAgenda';
import HistoryIcon from '@mui/icons-material/History';
import HorizontalSplitIcon from '@mui/icons-material/HorizontalSplit';
import CrisisAlertIcon from '@mui/icons-material/CrisisAlert';
import SegmentedControl from '../../common/SegmentedControl';
import { useDashboardLayout, type DashboardLayout } from '../../../hooks/useDashboardLayout';
import { useMainPanel, type MainPanel } from '../../../hooks/useMainPanel';
import { useHideIncompleteRadioIds } from '../../../hooks/useRadioIdVisibility';
import { Row, Section } from '../SettingsLayout';

/** `ai`: whether AI call analysis is on. Without it there are no incidents to choose. */
export default function DisplayPage({ ai }: { ai: boolean }) {
    const [dashboardLayout, setDashboardLayout] = useDashboardLayout();
    const [mainPanel, setMainPanel] = useMainPanel();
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
            {ai && (
                <Row
                    label="Main panel"
                    description="What the dashboard lists: every call, incidents, or both. Saved for this browser only."
                    control={
                        <SegmentedControl<MainPanel>
                            aria-label="Main panel"
                            size="small"
                            segments={[
                                { value: 'calls', label: 'Calls', icon: <HistoryIcon /> },
                                { value: 'split', label: 'Split', icon: <HorizontalSplitIcon /> },
                                { value: 'incidents', label: 'Incidents', icon: <CrisisAlertIcon /> },
                            ]}
                            value={mainPanel}
                            onChange={setMainPanel}
                        />
                    }
                />
            )}
            <Row
                label="Hide incomplete radio ID trails"
                description="In call conversations, show the participant trail only when every radio has an alias. Saved for this browser only."
                control={<Switch checked={hideIncompleteRadioIds} onChange={(_, checked) => setHideIncompleteRadioIds(checked)} inputProps={{ 'aria-label': 'Hide incomplete radio ID trails' }} />}
            />
        </Section>
    );
}
