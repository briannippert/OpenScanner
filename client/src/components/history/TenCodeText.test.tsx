import { fireEvent, render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { indexOverrides, meaningResolver } from '../../lib/tenCodes';
import { TenCodeContext } from './TenCodeContext';
import TenCodeText from './TenCodeText';

const nh = meaningResolver([{ frequency: 155, alphaTag: 'PD', state: 'NH' }], undefined, indexOverrides([]));
const text = 'Copy, 10-55 and 10-500.';

describe('TenCodeText', () => {
  it('shows only the meaning on hover', async () => {
    const { container } = render(
      <TenCodeContext.Provider value={nh}><TenCodeText text={text} alphaTag="PD" frequency={155} /></TenCodeContext.Provider>);
    expect(container).toHaveTextContent(text);
    fireEvent.mouseOver(screen.getByText('10-55'));
    expect((await screen.findByRole('tooltip')).textContent).toBe('Robbery');
  });

  it('marks only codes with a meaning, and lets the keyboard reach them', () => {
    const { container } = render(
      <TenCodeContext.Provider value={nh}><TenCodeText text={text} alphaTag="PD" frequency={155} /></TenCodeContext.Provider>);
    expect([...container.querySelectorAll('[tabindex="0"]')].map(e => e.textContent)).toEqual(['10-55']);
  });

  it('joins a separate letter only when that code is listed', () => {
    const { container } = render(
      <TenCodeContext.Provider value={nh}><TenCodeText text="10-54 S threats, 10-55 S too" alphaTag="PD" frequency={155} /></TenCodeContext.Provider>);
    expect([...container.querySelectorAll('[tabindex="0"]')].map(e => e.textContent)).toEqual(['10-54 S', '10-55']);
    expect(container).toHaveTextContent('10-54 S threats, 10-55 S too');
  });

  it('does not pass a tap on to the row', () => {
    const onRow = vi.fn();
    render(
      <TenCodeContext.Provider value={nh}>
        <div onClick={onRow}><TenCodeText text={text} alphaTag="PD" frequency={155} /></div>
      </TenCodeContext.Provider>);
    fireEvent.click(screen.getByText('10-55'));
    expect(onRow).not.toHaveBeenCalled();
  });

  it('is plain text without a resolver', () => {
    const { container } = render(<TenCodeText text={text} frequency={155} />);
    expect(container.innerHTML).toBe(text);
  });
});
