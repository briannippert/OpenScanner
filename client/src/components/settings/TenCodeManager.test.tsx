import { fireEvent, render as rtlRender, screen, waitFor } from '@testing-library/react';
import { ThemeProvider } from '@mui/material/styles';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import TenCodeManager from './TenCodeManager';
import theme from '../../theme/theme';
import { indexOverrides } from '../../lib/tenCodes';
import type { TenCodeOverride } from '../../types';

const onSave = vi.fn(async () => true);
const onReset = vi.fn(async () => true);
const renderManager = (overrides: TenCodeOverride[] = []) => rtlRender(
  <ThemeProvider theme={theme}>
    <TenCodeManager open onClose={() => {}} overrides={indexOverrides(overrides)} defaultState="NH" onSave={onSave} onReset={onReset} onOpened={() => {}} />
  </ThemeProvider>,
);
const search = (value: string) => fireEvent.change(screen.getByLabelText('Search 10-codes'), { target: { value } });

describe('TenCodeManager', () => {
  beforeEach(() => vi.clearAllMocks());

  it('saves an edited meaning for the default state', async () => {
    renderManager();
    search('10-50');
    const field = screen.getByLabelText('Meaning of 10-50');
    expect(field).toHaveValue('Homicide');
    fireEvent.change(field, { target: { value: ' Accident ' } });
    fireEvent.blur(field);
    await waitFor(() => expect(onSave).toHaveBeenCalledWith({ state: 'NH', code: '50', meaning: 'Accident', hidden: false }));
  });

  it('does not save an unchanged or cleared meaning', () => {
    renderManager();
    search('10-50');
    const field = screen.getByLabelText('Meaning of 10-50');
    fireEvent.change(field, { target: { value: '' } });
    fireEvent.blur(field);
    expect(onSave).not.toHaveBeenCalled();
  });

  it('keeps what was typed when saving fails', async () => {
    onSave.mockResolvedValueOnce(false);
    renderManager();
    search('10-50');
    const field = screen.getByLabelText('Meaning of 10-50');
    fireEvent.change(field, { target: { value: 'Accident' } });
    fireEvent.blur(field);
    await waitFor(() => expect(onSave).toHaveBeenCalled());
    expect(field).toHaveValue('Accident');
  });

  it('hides a code, and resets or deletes a changed one', () => {
    renderManager([
      { state: 'NH', code: '51', meaning: 'Changed', hidden: false },
      { state: 'NH', code: '510', meaning: 'Added', hidden: false },
    ]);
    search('10-5');
    fireEvent.click(screen.getByLabelText('Hide: 10-50'));
    expect(onSave).toHaveBeenCalledWith({ state: 'NH', code: '50', meaning: '', hidden: true });
    fireEvent.click(screen.getByLabelText('Reset to default: 10-51'));
    expect(onReset).toHaveBeenCalledWith('NH', '51');
    fireEvent.click(screen.getByLabelText('Delete: 10-510'));
    expect(onReset).toHaveBeenCalledWith('NH', '510');
  });

  it('adds a code', async () => {
    renderManager();
    fireEvent.change(screen.getByLabelText('New code'), { target: { value: '10-200' } });
    fireEvent.change(screen.getByLabelText('New meaning'), { target: { value: 'Drugs' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add' }));
    await waitFor(() => expect(onSave).toHaveBeenCalledWith({ state: 'NH', code: '200', meaning: 'Drugs', hidden: false }));
  });
});
