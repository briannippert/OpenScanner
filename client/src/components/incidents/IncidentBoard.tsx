import { memo, useEffect, type RefObject } from 'react';
import { Box } from '@mui/material';
import { alpha } from '@mui/material/styles';
import { CALL_GROUPS, callTypeLabel, groupOf } from '../../lib/callTypes';
import {
  describeIncident, FLASH_MS, incidentChannels, isOver, isUrgent, shortAge, splitAddress,
  type BoardIncident, type BoardState,
} from '../../lib/incidentBoard';
import { accent, status, surface, text, typography } from '../../theme/tokens';
import { pretty, statusColor } from './statusStyle';

interface Props {
  /** The list itself, for the page to focus. */
  ref: RefObject<HTMLDivElement | null>;
  incidents: BoardIncident[];
  board: BoardState;
  toneOutIds: ReadonlySet<string>;
  selectedId: string | null;
  onOpen: (id: string) => void;
}

const clockFormat = new Intl.DateTimeFormat([], { hour: '2-digit', minute: '2-digit' });

/** Columns drop out as the board itself narrows, which it does when an incident opens beside it. */
const boardSx = {
  flex: 1, minHeight: 0, overflowY: 'auto', containerType: 'inline-size', outline: 'none', fontSize: 13,
  '&:focus-visible:not(:has(.selected))': { boxShadow: `inset 0 0 0 2px ${accent.main}` },
  '& .row': {
    display: 'grid', alignItems: 'center', columnGap: '12px', px: 1.5, minHeight: 32,
    gridTemplateColumns: '8px 64px 34px 128px 84px minmax(0, 1fr) 150px minmax(0, 170px) 40px',
    gridTemplateAreas: '"dot time age type stat what chan units calls"',
    borderBottom: `1px solid ${surface.border}`,
  },
  '& .head': {
    position: 'sticky', top: 0, zIndex: 1, bgcolor: surface.raised, color: text.secondary,
    fontSize: 11, fontWeight: 700,
  },
  '& .inc': { cursor: 'pointer', scrollMarginTop: '34px' },
  '& .inc:hover': { bgcolor: surface.raised },
  '& .row > *': { overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap', minWidth: 0 },
  '& .dot': { gridArea: 'dot' }, '& .time': { gridArea: 'time' }, '& .age': { gridArea: 'age' },
  '& .type': { gridArea: 'type', fontWeight: 700 }, '& .stat': { gridArea: 'stat', fontWeight: 700 },
  '& .what': { gridArea: 'what' }, '& .chan': { gridArea: 'chan' }, '& .units': { gridArea: 'units' },
  '& .calls': { gridArea: 'calls', textAlign: 'right' },
  '& .inc .time, & .inc .age, & .inc .calls': { fontFamily: typography.mono, fontSize: 12, color: text.secondary },
  '& .inc .units, & .headline, & .inc .chan': { color: text.secondary },
  '& .headline': { ml: 1 },
  '& .unread': { width: 8, height: 8, borderRadius: '50%', bgcolor: status.warn, display: 'block' },
  '& .over, & .inc.over .chan': { color: text.disabled },
  '& .over .type, & .over .stat': { color: `${text.disabled} !important`, fontWeight: 500 },
  '& .flash': { bgcolor: alpha(status.warn, 0.22) },
  '& .urgent': { bgcolor: alpha(status.error, 0.32) },
  '& .inc.selected': { bgcolor: alpha(accent.main, 0.14), boxShadow: `inset 3px 0 0 ${accent.main}` },
  '@container (max-width: 1040px)': {
    '& .units': { display: 'none' },
    '& .row': {
      gridTemplateColumns: '8px 64px 34px 128px 84px minmax(0, 1fr) 150px 40px',
      gridTemplateAreas: '"dot time age type stat what chan calls"',
    },
  },
  '@container (max-width: 720px)': {
    '& .head': { display: 'none' },
    '& .time': { display: 'none' },
    '& .row': {
      gridTemplateColumns: '8px minmax(0, auto) minmax(0, 1fr) auto 34px',
      gridTemplateAreas: '"dot type stat chan age" "dot what what what calls"',
      rowGap: '2px', py: 1, minHeight: 56,
    },
    '& .age': { textAlign: 'right' },
  },
} as const;

interface RowProps {
  inc: BoardIncident;
  age: string;
  over: boolean;
  urgent: boolean;
  flash: boolean;
  unread: boolean;
  selected: boolean;
  onOpen: (id: string) => void;
}

/** One incident. Everything that changes with time is a prop, so a selection or a tick redraws only the rows it alters. */
const Row = memo(function Row({ inc, age, over, urgent, flash, unread, selected, onOpen }: RowProps) {
  const stat = over ? 'cleared' : inc.status;
  const street = splitAddress(inc.location).street;
  const line = describeIncident(inc);
  const units = inc.units.join(', ');
  const channels = incidentChannels(inc);
  return (
    <div
      role="row"
      aria-selected={selected}
      data-urgent={urgent || undefined}
      className={['row inc', over && 'over', urgent ? 'urgent' : flash && 'flash', selected && 'selected'].filter(Boolean).join(' ')}
      onClick={() => onOpen(inc.id)}
    >
      <span className="dot" role="gridcell">{unread && <span className="unread" role="img" aria-label="New" />}</span>
      <span className="time" role="gridcell">{clockFormat.format(inc.last)}</span>
      <span className="age" role="gridcell">{age}</span>
      <span className="type" role="gridcell" style={{ color: CALL_GROUPS[groupOf(inc.callType)].color }}>{callTypeLabel(inc.callType)}</span>
      <span className="stat" role="gridcell" style={{ color: statusColor(stat) }}>{pretty(stat)}</span>
      <span className="what" role="gridcell" title={[street, line].filter(Boolean).join(' · ')}>
        {street}{line && <span className={street ? 'headline' : undefined}>{line}</span>}
      </span>
      <span className="chan" role="gridcell" title={channels.join(', ')}>
        {channels[0]}{channels.length > 1 && ` +${channels.length - 1}`}
      </span>
      <span className="units" role="gridcell" title={units}>{units}</span>
      <span className="calls" role="gridcell" aria-label={`${inc.calls.length} calls`}>{inc.calls.length}</span>
    </div>
  );
});

/** The dense list of incidents. The page owns the keys; this follows the selection. */
function IncidentBoard({ ref, incidents, board, toneOutIds, selectedId, onOpen }: Props) {
  useEffect(() => {
    if (selectedId) ref.current?.querySelector('[aria-selected=true]')?.scrollIntoView?.({ block: 'nearest' });
  }, [ref, selectedId]);
  const { now } = board;

  return (
    <Box ref={ref} sx={boardSx} role="grid" aria-label="Incidents" tabIndex={0}>
      <div className="row head" role="row">
        <span className="dot" role="columnheader" aria-label="New" />
        <span className="time" role="columnheader">Time</span>
        <span className="age" role="columnheader">Age</span>
        <span className="type" role="columnheader">Type</span>
        <span className="stat" role="columnheader">Status</span>
        <span className="what" role="columnheader">Location and headline</span>
        <span className="chan" role="columnheader">Channel</span>
        <span className="units" role="columnheader">Units</span>
        <span className="calls" role="columnheader">Calls</span>
      </div>
      {incidents.map(inc => {
        const over = isOver(inc, now);
        return (
          <Row
            key={inc.id} inc={inc} age={shortAge(now - inc.last)} over={over}
            urgent={!over && !board.read.has(inc.id) && isUrgent(inc, toneOutIds)}
            flash={now - (board.changed.get(inc.id) ?? 0) < FLASH_MS} unread={board.unread.has(inc.id)}
            selected={inc.id === selectedId} onOpen={onOpen}
          />
        );
      })}
    </Box>
  );
}

export default memo(IncidentBoard);
