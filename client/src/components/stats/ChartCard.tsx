import React, { useState } from 'react';
import { Box, IconButton, Tooltip } from '@mui/material';
import TableRowsOutlinedIcon from '@mui/icons-material/TableRowsOutlined';
import BarChartIcon from '@mui/icons-material/BarChart';
import SectionCard from '../common/SectionCard';

interface Props {
  title: string;
  /** Controls beside the table switch (e.g. a metric toggle). */
  controls?: React.ReactNode;
  /** The same figures as a table; adds a switch between the two. */
  table?: React.ReactNode;
  children: React.ReactNode;
}

/** A card holding one chart, with a switch to see its figures as a table. */
const ChartCard: React.FC<Props> = ({ title, controls, table, children }) => {
  const [asTable, setAsTable] = useState(false);
  return (
    <SectionCard
      title={title}
      action={(controls || table) && (
        <Box sx={{ display: 'flex', alignItems: 'center', gap: 1 }}>
          {controls}
          {table && (
            <Tooltip title={asTable ? 'Show as chart' : 'Show as table'}>
              <IconButton size="small" aria-pressed={asTable} aria-label={`Show ${title.toLowerCase()} as a table`} onClick={() => setAsTable(v => !v)}>
                {asTable ? <BarChartIcon fontSize="small" /> : <TableRowsOutlinedIcon fontSize="small" />}
              </IconButton>
            </Tooltip>
          )}
        </Box>
      )}
    >
      {asTable && table ? table : children}
    </SectionCard>
  );
};

export default ChartCard;
