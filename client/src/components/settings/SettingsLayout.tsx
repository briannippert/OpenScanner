import React, { use, useEffect, useRef } from 'react';
import { Box, Typography } from '@mui/material';
import { FocusContext } from './focusContext';
import type { SettingsFocus } from './settingsSections';

// A titled, bordered settings section (card).
export const Section: React.FC<{ title?: string; children: React.ReactNode }> = ({ title, children }) => (
    <Box sx={{ border: '1px solid', borderColor: 'surface.border', borderRadius: 2, p: 2, mb: 2, bgcolor: 'surface.base' }}>
        {title && (
            <Typography variant="subtitle2" sx={{ fontWeight: 700, letterSpacing: 0.5, textTransform: 'uppercase', color: 'text.secondary', mb: 1.5 }}>
                {title}
            </Typography>
        )}
        {children}
    </Box>
);

// Rows remount while settings reload; scroll to a searched-for one only the first time.
const scrolledTo = new WeakSet<SettingsFocus>();

// One settings row: label + description on the left, control on the right.
// On a narrow screen a wide control (a select, a text field) wraps under the label.
export const Row: React.FC<{ label: string; description?: string; control: React.ReactNode }> = ({ label, description, control }) => {
    const focus = use(FocusContext);
    const focused = focus?.setting === label;
    const ref = useRef<HTMLDivElement>(null);
    useEffect(() => {
        if (!focus || !focused || scrolledTo.has(focus)) return;
        scrolledTo.add(focus);
        ref.current?.scrollIntoView?.({ block: 'center' });
    }, [focus, focused]);
    return (
    <Box ref={ref} data-focused={focused || undefined} sx={{
        display: 'flex', flexWrap: 'wrap', alignItems: 'center', justifyContent: 'space-between', columnGap: 2, rowGap: 1, py: 0.75,
        ...(focused && { mx: -1, px: 1, borderRadius: 1, bgcolor: 'action.selected', boxShadow: (t) => `inset 3px 0 0 ${t.palette.primary.main}` }),
    }}>
        <Box sx={{ flex: '1 1 180px', minWidth: 0 }}>
            <Typography variant="body2" fontWeight={600}>{label}</Typography>
            {description && <Typography variant="caption" color="text.secondary">{description}</Typography>}
        </Box>
        <Box sx={{ flexShrink: 0, maxWidth: '100%' }}>{control}</Box>
    </Box>
    );
};
