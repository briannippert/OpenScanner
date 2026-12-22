import { Button, CircularProgress, Typography } from '@mui/material';
import DeleteForeverIcon from '@mui/icons-material/DeleteForever';
import FormDialog from '../../common/FormDialog';
import { formatBytes } from '../formatBytes';
import type { Storage } from '../useStorage';

/** Rendered by Settings itself, not its page, so a page reload doesn't close it. */
export default function DeleteRecordingsDialog({ storage: { storage, confirmDelete, setConfirmDelete, deleting, handleDeleteAllRecordings } }: { storage: Storage }) {
    return (
        <FormDialog
            open={confirmDelete}
            onClose={() => !deleting && setConfirmDelete(false)}
            title="Delete All Recordings?"
            icon={<DeleteForeverIcon />}
            maxWidth="xs"
            disableClose={deleting}
            actions={
                <>
                    <Button onClick={() => setConfirmDelete(false)} disabled={deleting} color="inherit">Cancel</Button>
                    <Button
                        color="error"
                        variant="contained"
                        onClick={handleDeleteAllRecordings}
                        disabled={deleting}
                        startIcon={deleting ? <CircularProgress size={16} color="inherit" /> : <DeleteForeverIcon />}
                    >
                        {deleting ? 'Deleting…' : 'Delete All'}
                    </Button>
                </>
            }
        >
            <Typography variant="body2">
                This permanently deletes all recorded audio files and their transmission
                history{storage ? ` (${storage.recordingsCount} recording${storage.recordingsCount === 1 ? '' : 's'}, ${formatBytes(storage.recordingsBytes)})` : ''}.
                This cannot be undone.
            </Typography>
        </FormDialog>
    );
}
