import { Fragment, memo, useContext, useMemo } from 'react';
import { Box, Tooltip } from '@mui/material';
import { splitTenCodes } from '../../lib/tenCodes';
import { TenCodeContext } from './TenCodeContext';

interface Props {
  text?: string | null;
  /** The channel the text was heard on, which decides the state whose codes apply. */
  alphaTag?: string;
  frequency: number;
}

/** A transcript or summary with the meaning of each known 10-code in a tooltip (hover, focus or tap). */
function TenCodeText({ text, alphaTag, frequency }: Props) {
  const meaningFor = useContext(TenCodeContext);
  const parts = useMemo(() => splitTenCodes(text ?? ''), [text]);
  return parts.map((part, i) => {
    const plain = part.code && meaningFor?.(part.code, alphaTag, frequency);
    const suffixed = part.apart && meaningFor?.(part.apart.code, alphaTag, frequency);
    // An unlisted suffix means the same as the plain code; then the letter isn't part of it.
    const joined = !!suffixed && suffixed !== plain;
    const meaning = joined ? suffixed : plain;
    const rest = part.apart?.text ?? '';
    if (!meaning) return <Fragment key={i}>{part.text}{rest}</Fragment>;
    return (
      <Fragment key={i}>
        <Tooltip title={meaning} describeChild arrow enterTouchDelay={0} leaveTouchDelay={4000}>
          <Box
            component="span"
            tabIndex={0}
            // A tap here asks what the code means; it must not also act on the row.
            onClick={e => e.stopPropagation()}
            sx={{
              borderRadius: '2px', textDecoration: 'underline dotted', textUnderlineOffset: '3px', whiteSpace: 'nowrap',
              '@media print': { textDecoration: 'none' },
            }}
          >
            {part.text}{joined && rest}
          </Box>
        </Tooltip>
        {!joined && rest}
      </Fragment>
    );
  });
}

export default memo(TenCodeText);
