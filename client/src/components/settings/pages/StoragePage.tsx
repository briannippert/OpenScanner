import { Box, Button, LinearProgress, Typography } from '@mui/material';
import DeleteForeverIcon from '@mui/icons-material/DeleteForever';
import DownloadIcon from '@mui/icons-material/Download';
import { apiBase } from '../../common/apiBase';
import { Row, Section } from '../SettingsLayout';
import { formatBytes } from '../formatBytes';
import type { Storage } from '../useStorage';

export default function StoragePage({ storage: { storage, setConfirmDelete } }: { storage: Storage }) {
    return (
        <>
            <Section>
                {storage ? (
                    <Box>
                        {storage.diskTotalBytes > 0 && (
                            <Box sx={{ mb: 1.5 }}>
                                <Box display="flex" justifyContent="space-between">
                                    <Typography variant="caption" color="text.secondary">Disk used</Typography>
                                    <Typography variant="caption" color="text.secondary">
                                        {formatBytes(storage.diskTotalBytes - storage.diskFreeBytes)} / {formatBytes(storage.diskTotalBytes)}
                                        {' '}({formatBytes(storage.diskFreeBytes)} free)
                                    </Typography>
                                </Box>
                                <LinearProgress
                                    variant="determinate"
                                    value={Math.min(100, ((storage.diskTotalBytes - storage.diskFreeBytes) / storage.diskTotalBytes) * 100)}
                                    sx={{ mt: 0.5, height: 6, borderRadius: 3 }}
                                />
                            </Box>
                        )}
                        <Box display="flex" justifyContent="space-between" sx={{ mb: 0.5 }}>
                            <Typography variant="body2" color="text.secondary">Recordings ({storage.recordingsCount})</Typography>
                            <Typography variant="body2">{formatBytes(storage.recordingsBytes)}</Typography>
                        </Box>
                        <Box display="flex" justifyContent="space-between">
                            <Typography variant="body2" color="text.secondary">Database</Typography>
                            <Typography variant="body2">{formatBytes(storage.databaseBytes)}</Typography>
                        </Box>
                        <Button
                            variant="outlined"
                            color="error"
                            size="small"
                            fullWidth
                            startIcon={<DeleteForeverIcon />}
                            onClick={() => setConfirmDelete(true)}
                            disabled={storage.recordingsCount === 0}
                            sx={{ mt: 1.5 }}
                        >
                            Delete All Recordings
                        </Button>
                    </Box>
                ) : (
                    <Typography variant="caption" color="text.secondary">Loading…</Typography>
                )}
            </Section>
            <Section>
                <Row
                    label="Download transcripts"
                    description="Every transcribed transmission (time, channel, IDs and text) as a CSV file."
                    control={
                        <Button
                            size="small"
                            variant="outlined"
                            startIcon={<DownloadIcon />}
                            component="a"
                            href={`${apiBase()}/api/transcription/export`}
                            download
                            sx={{ whiteSpace: 'nowrap', flexShrink: 0 }}
                        >
                            Download
                        </Button>
                    }
                />
                <Row
                    label="Download recordings"
                    description="Every recording's raw audio as a ZIP, with a CSV listing each file's time, channel, IDs and transcript. Can be large."
                    control={
                        <Button
                            size="small"
                            variant="outlined"
                            startIcon={<DownloadIcon />}
                            component="a"
                            href={`${apiBase()}/api/transcription/export/audio`}
                            download
                            sx={{ whiteSpace: 'nowrap', flexShrink: 0 }}
                        >
                            Download
                        </Button>
                    }
                />
            </Section>
        </>
    );
}
