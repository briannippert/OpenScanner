import React from 'react';
import { Box } from '@mui/material';
import { MONO } from './chartFormat';

/** The figures behind a chart as a plain table, for screen readers and for reading exact values. */
const ChartTable: React.FC<{ caption: string; columns: string[]; rows: (string | number)[][] }> = ({ caption, columns, rows }) => (
  <Box sx={{ maxHeight: 320, overflow: 'auto' }}>
    <Box component="table" sx={{
      width: '100%', borderCollapse: 'collapse', fontSize: '0.8rem',
      '& th, & td': { py: 0.5, px: 1, borderBottom: '1px solid', borderColor: 'surface.border', textAlign: 'right', whiteSpace: 'nowrap' },
      '& th:first-of-type, & td:first-of-type': { textAlign: 'left' },
      '& th': { color: 'text.secondary', fontWeight: 600, position: 'sticky', top: 0, bgcolor: 'surface.surface' },
      '& td': { fontFamily: MONO, fontVariantNumeric: 'tabular-nums' },
    }}>
      <caption style={{ position: 'absolute', width: 1, height: 1, overflow: 'hidden', clip: 'rect(0 0 0 0)' }}>{caption}</caption>
      <thead><tr>{columns.map(c => <th key={c} scope="col">{c}</th>)}</tr></thead>
      <tbody>{rows.map((r, i) => <tr key={i}>{r.map((v, j) => <td key={j}>{typeof v === 'number' ? v.toLocaleString('en-US') : v}</td>)}</tr>)}</tbody>
    </Box>
  </Box>
);

export default ChartTable;
