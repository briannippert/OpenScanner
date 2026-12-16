import { GroupMuteButton, TagMuteControls } from './LiveMute';
import { useState } from 'react';
import { Box, Button, FormControlLabel, IconButton, Switch, TextField, Typography } from '@mui/material';
import DeleteIcon from '@mui/icons-material/Delete';
import type { useScanGroups } from '../../hooks/useScanGroups';

export default function ScanGroupManager({
  groups,
  groupError,
  changeGroup,
}: ReturnType<typeof useScanGroups>) {
  const [groupName, setGroupName] = useState('');
  return (
    <Box
      sx={{ mb: 2, p: 2, border: 1, borderColor: 'divider', borderRadius: 2, bgcolor: 'background.default' }}
    >
      <Typography variant="subtitle1" fontWeight={700}>
        Scan groups
      </Typography>
      <Typography variant="body2" color="text.secondary" sx={{ mb: 1.5 }}>
        Organize channels and control which groups are scanned.
      </Typography>
      {groupError && <Typography color="error">{groupError}</Typography>}
      <Box display="flex" gap={1}>
        <TextField
          size="small"
          label="New group"
          value={groupName}
          onChange={(e) => setGroupName(e.target.value)}
        />
        <Button
          disabled={!groupName.trim()}
          onClick={async () => {
            if (await changeGroup('POST', undefined, groupName.trim())) setGroupName('');
          }}
        >
          Add group
        </Button>
      </Box>
      {groups.map((g) => (
        <Box
          key={g.id}
          display="flex"
          alignItems="center"
          gap={1}
          sx={{ mt: 1, p: 1, border: 1, borderColor: 'divider', borderRadius: 1, flexWrap: 'wrap' }}
        >
          <TextField
            size="small"
            label="Group name"
            defaultValue={g.name}
            key={`${g.id}-${g.name}`}
            onBlur={(e) => {
              if (e.target.value.trim() && e.target.value.trim() !== g.name)
                void changeGroup('PUT', g, e.target.value);
            }}
          />
          <GroupMuteButton group={g} />
          <FormControlLabel
            label="Avoid group"
            control={
              <Switch
                checked={g.avoid}
                onChange={(e) => void changeGroup('PUT', { ...g, avoid: e.target.checked })}
              />
            }
          />
          <IconButton
            aria-label={`Delete group ${g.name}`}
            onClick={() => {
              if (window.confirm(`Delete group ${g.name}? Channels will become ungrouped.`))
                void changeGroup('DELETE', g);
            }}
          >
            <DeleteIcon />
          </IconButton>
        </Box>
      ))}
      <TagMuteControls />
    </Box>
  );
}
