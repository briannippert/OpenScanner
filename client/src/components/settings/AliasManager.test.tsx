import { render as rtlRender, screen, fireEvent } from '@testing-library/react';
import { ThemeProvider } from '@mui/material/styles';
import type { ReactElement } from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import AliasManager from './AliasManager';
import theme from '../../theme/theme';
import type { AliasCandidate, RadioAlias } from '../../types';

const render = (ui: ReactElement) => rtlRender(<ThemeProvider theme={theme}>{ui}</ThemeProvider>);

const candidates: AliasCandidate[] = [
  { alphaTag: 'Fire', frequency: 155.0, kind: 'SRC', value: 1201, count: 9 },
  { alphaTag: 'Fire', frequency: 155.0, kind: 'TG', value: 7, count: 3 },
  { alphaTag: 'Police', frequency: 460.0, kind: 'SRC', value: 3300, count: 5 },
];
const aliases: RadioAlias[] = [
  { id: 1, kind: 'SRC', value: 1201, name: 'Engine 12', alphaTag: 'Fire', frequency: 155.0 },
  { id: 2, kind: 'SRC', value: 4444, name: 'Chief', alphaTag: 'Police', frequency: 460.0 },
];

const onSave = vi.fn();
const onDelete = vi.fn();

const renderManager = () => render(
  <AliasManager
    open
    onClose={() => {}}
    candidates={candidates}
    aliases={aliases}
    onSave={onSave}
    onDelete={onDelete}
    onImport={async () => 0}
    onOpened={() => {}}
  />,
);

const search = (text: string) => fireEvent.change(screen.getByLabelText('Search aliases'), { target: { value: text } });

describe('AliasManager', () => {
  beforeEach(() => vi.clearAllMocks());

  it('searches by ID across channels', () => {
    renderManager();
    search('3300');
    expect(screen.getByTestId('alias-row-SRC-3300')).toBeInTheDocument();
    expect(screen.queryByTestId('alias-row-SRC-1201')).not.toBeInTheDocument();
    expect(screen.getByText(/Police — 460\.0000 MHz/)).toBeInTheDocument();
  });

  it('searches by alias name', () => {
    renderManager();
    search('chief');
    expect(screen.getByTestId('alias-row-SRC-4444')).toBeInTheDocument();
    expect(screen.queryByTestId('alias-row-SRC-3300')).not.toBeInTheDocument();
  });

  it('searches by channel tag and includes all of its rows', () => {
    renderManager();
    search('fire');
    expect(screen.getByTestId('alias-row-SRC-1201')).toBeInTheDocument();
    expect(screen.getByTestId('alias-row-TG-7')).toBeInTheDocument();
    expect(screen.queryByTestId('alias-row-SRC-3300')).not.toBeInTheDocument();
  });

  it('shows an empty state when nothing matches', () => {
    renderManager();
    search('zzz');
    expect(screen.getByText(/No aliases or IDs match/)).toBeInTheDocument();
  });

  it('adds an alias for an ID that has not been seen', () => {
    renderManager();
    const add = screen.getAllByRole('button', { name: 'Add' })[0];
    expect(add).toBeDisabled();
    fireEvent.change(screen.getByLabelText('New SRC ID'), { target: { value: '999' } });
    fireEvent.change(screen.getByLabelText('New SRC name'), { target: { value: 'Ladder 9' } });
    expect(add).toBeEnabled();
    fireEvent.click(add);
    expect(onSave).toHaveBeenCalledWith({
      id: undefined, kind: 'SRC', value: 999, name: 'Ladder 9', alphaTag: 'Fire', frequency: 155.0,
    });
  });

  it('updates rather than duplicates when adding an existing ID', () => {
    renderManager();
    fireEvent.change(screen.getByLabelText('New SRC ID'), { target: { value: '1201' } });
    fireEvent.change(screen.getByLabelText('New SRC name'), { target: { value: 'Engine 12A' } });
    fireEvent.click(screen.getAllByRole('button', { name: 'Add' })[0]);
    expect(onSave).toHaveBeenCalledWith(expect.objectContaining({ id: 1, value: 1201, name: 'Engine 12A' }));
  });

  it('removes an alias with the delete button', () => {
    renderManager();
    fireEvent.click(screen.getByLabelText('Remove alias for SRC 1201'));
    expect(onDelete).toHaveBeenCalledWith(1);
  });

  it('does not save when a name is blurred unchanged', () => {
    renderManager();
    const field = screen.getByLabelText('SRC 1201 name');
    fireEvent.focus(field);
    fireEvent.blur(field);
    expect(onSave).not.toHaveBeenCalled();
    expect(onDelete).not.toHaveBeenCalled();
  });

  it('saves a renamed row on blur', () => {
    renderManager();
    const field = screen.getByLabelText('TG 7 name');
    fireEvent.change(field, { target: { value: 'Dispatch' } });
    fireEvent.blur(field);
    expect(onSave).toHaveBeenCalledWith({
      id: undefined, kind: 'TG', value: 7, name: 'Dispatch', alphaTag: 'Fire', frequency: 155.0,
    });
  });
});
