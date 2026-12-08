import { Drawer, List, ListItemButton, ListItemIcon, ListItemText, Typography, Box } from '@mui/material';

export interface DeckMenuItem {
  key: string;
  label: string;
  icon: React.ReactNode;
  onSelect: () => void;
  hint?: string;
}

interface Props {
  open: boolean;
  onClose: () => void;
  items: DeckMenuItem[];
}

/** The Start-button menu: everything that isn't a tab. */
export default function DeckMenu({ open, onClose, items }: Props) {
  return (
    <Drawer anchor="right" open={open} onClose={onClose} slotProps={{ paper: { sx: { width: 380, bgcolor: 'surface.raised' } } }}>
      <Box sx={{ px: 3, pt: 2.5, pb: 1 }}>
        <Typography variant="h6">OpenScanner</Typography>
      </Box>
      <List sx={{ px: 1.5 }}>
        {items.map((item, i) => (
          <ListItemButton
            key={item.key}
            autoFocus={i === 0}
            onClick={() => { onClose(); item.onSelect(); }}
            sx={{ mb: 0.5 }}
          >
            <ListItemIcon sx={{ minWidth: 44 }}>{item.icon}</ListItemIcon>
            <ListItemText primary={item.label} secondary={item.hint} slotProps={{ primary: { sx: { fontSize: '1.1rem' } } }} />
          </ListItemButton>
        ))}
      </List>
    </Drawer>
  );
}
