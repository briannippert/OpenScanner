import { useId, useState, type ReactNode } from 'react';
import { flushSync } from 'react-dom';
import { Box, Button, Typography } from '@mui/material';
import ExpandMoreIcon from '@mui/icons-material/ExpandMore';

interface Props {
    title: string;
    /** What is set inside, shown while closed. */
    summary?: string;
    /** Something inside needs correcting, so it can't be hidden. */
    invalid?: boolean;
    children: ReactNode;
}

/** Rarely needed settings behind a heading that opens them. */
export default function Disclosure({ title, summary, invalid = false, children }: Props) {
    const [opened, setOpen] = useState(false);
    const open = opened || invalid;
    const id = useId();
    return (
        <Box>
            <Box sx={{ display: 'flex', alignItems: 'center', gap: 1, minWidth: 0 }}>
                <Button size="small" color="inherit" onClick={() => setOpen(!open)} aria-expanded={open} aria-controls={id}
                    startIcon={<ExpandMoreIcon sx={{ transform: open ? undefined : 'rotate(-90deg)', transition: 'transform 0.15s' }} />}>
                    {title}
                </Button>
                {!open && summary && <Typography variant="caption" color="text.secondary" noWrap>{summary}</Typography>}
            </Box>
            {/* Kept mounted so a form still validates it. The browser can only point at a visible
                field, so a rejected one opens this before the browser looks for it. */}
            <Box id={id} onInvalidCapture={() => flushSync(() => setOpen(true))}
                sx={{ display: open ? 'flex' : 'none', flexDirection: 'column', gap: 2, pt: 1.5 }}>
                {children}
            </Box>
        </Box>
    );
}
