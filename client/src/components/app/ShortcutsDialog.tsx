import { Box, Typography } from '@mui/material';
import KeyboardIcon from '@mui/icons-material/Keyboard';
import FormDialog from '../common/FormDialog';
import { paletteShortcut, SHORTCUTS } from '../../lib/shortcuts';
import { surface, typography } from '../../theme/tokens';

const ROWS = [...SHORTCUTS.map(s => ({ key: s.key.toUpperCase(), label: s.label })), { key: paletteShortcut(), label: 'Search transcripts, channels, settings and commands' }];

export default function ShortcutsDialog({ open, onClose }: { open: boolean; onClose: () => void }) {
  return (
    <FormDialog open={open} onClose={onClose} title="Keyboard shortcuts" icon={<KeyboardIcon />} maxWidth="xs">
      <Box component="dl" sx={{ m: 0, display: 'grid', gridTemplateColumns: 'auto 1fr', columnGap: 2, rowGap: 1.25, alignItems: 'center' }}>
        {ROWS.map(r => (
          <Box key={r.key} sx={{ display: 'contents' }}>
            <Box component="dt">
              <Box component="kbd" sx={{
                display: 'inline-block', minWidth: 28, textAlign: 'center', px: 0.75, py: 0.25, borderRadius: '5px', whiteSpace: 'nowrap',
                fontFamily: typography.mono, fontSize: '0.75rem', fontWeight: 600, bgcolor: surface.raised, border: `1px solid ${surface.borderStrong}`,
              }}>{r.key}</Box>
            </Box>
            <Typography component="dd" variant="body2" sx={{ m: 0 }}>{r.label}</Typography>
          </Box>
        ))}
      </Box>
    </FormDialog>
  );
}
