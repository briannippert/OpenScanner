import { Button, CircularProgress, Typography } from '@mui/material';
import RestartAltIcon from '@mui/icons-material/RestartAlt';
import FormDialog from '../../common/FormDialog';
import type { Power } from '../usePower';

/** Rendered by Settings itself, not its page, so a page reload doesn't close it. */
export default function RebootDialog({ power: { confirmReboot, setConfirmReboot, rebooting, rebootError, handleReboot } }: { power: Power }) {
    return (
        <FormDialog
            open={confirmReboot}
            onClose={() => !rebooting && setConfirmReboot(false)}
            title="Reboot?"
            icon={<RestartAltIcon />}
            maxWidth="xs"
            disableClose={rebooting}
            actions={
                <>
                    <Button onClick={() => setConfirmReboot(false)} disabled={rebooting} color="inherit">Cancel</Button>
                    <Button
                        color="warning"
                        variant="contained"
                        onClick={handleReboot}
                        disabled={rebooting}
                        startIcon={rebooting ? <CircularProgress size={16} color="inherit" /> : <RestartAltIcon />}
                    >
                        {rebooting ? 'Rebooting…' : 'Reboot'}
                    </Button>
                </>
            }
        >
            <Typography variant="body2">
                The device restarts now. Scanning, recording and live audio stop for everyone
                until it is back up, usually within a minute or two.
            </Typography>
            {rebootError && (
                <Typography variant="body2" color="error" sx={{ mt: 1.5 }}>{rebootError}</Typography>
            )}
        </FormDialog>
    );
}
