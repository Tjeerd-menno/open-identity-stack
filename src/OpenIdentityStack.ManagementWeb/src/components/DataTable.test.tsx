import { fireEvent, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, it, vi } from 'vitest';
import { renderManagementWeb } from '@/test/render';
import { DataTable } from './DataTable';

it('announces an empty result outside the wide table', () => {
  renderManagementWeb(<DataTable columns={[]} rows={[]} getRowKey={String} emptyTitle="No users found" />);
  expect(screen.getByRole('status')).toHaveTextContent('No users found');
  expect(screen.queryByRole('table')).not.toBeInTheDocument();
});

it('opens a row with a click or keyboard and ignores selection and nested controls', async () => {
  const user = userEvent.setup();
  const open = vi.fn();
  const copy = vi.fn();
  renderManagementWeb(
    <DataTable rows={['Alice']} getRowKey={name => name} rowLabel={name => 'Open ' + name} onRowClick={open}
      columns={[
        { key: 'name', header: 'Name', render: name => <span>{name}</span> },
        { key: 'actions', header: '', render: () => <button onClick={copy}>Copy</button> },
      ]} />
  );

  const name = screen.getByText('Alice');
  const selection = window.getSelection()!;
  selection.selectAllChildren(name);
  fireEvent.click(name);
  selection.removeAllRanges();
  fireEvent.pointerDown(name, { clientX: 10, clientY: 10 });
  fireEvent.click(name, { detail: 1, clientX: 60, clientY: 10 });
  await user.click(screen.getByRole('button', { name: 'Copy' }));
  expect(copy).toHaveBeenCalledOnce();
  expect(open).not.toHaveBeenCalled();
  await user.click(name);
  expect(open).toHaveBeenCalledWith('Alice');
  screen.getByRole('button', { name: 'Open Alice' }).focus();
  await user.keyboard('{Enter}');
  expect(open).toHaveBeenCalledTimes(2);
});
