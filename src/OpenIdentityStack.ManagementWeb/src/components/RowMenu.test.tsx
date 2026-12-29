import { fireEvent, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { renderManagementWeb } from '@/test/render';
import { RowMenu } from './RowMenu';

describe('RowMenu', () => {
  it('mounts lazily, opens on click without bubbling, and invokes item handlers', async () => {
    const user = userEvent.setup();
    const rowClick = vi.fn();
    const onDelete = vi.fn();

    renderManagementWeb(
      <div onClick={rowClick}>
        <RowMenu
          items={[
            { label: 'Copy ID', icon: 'copy', onClick: vi.fn() },
            { separator: true },
            { label: 'Delete item', icon: 'trash-2', danger: true, onClick: onDelete },
          ]}
        />
      </div>
    );

    const trigger = screen.getByRole('button', { name: 'Row actions' });
    expect(trigger).toHaveAttribute('aria-haspopup', 'menu');
    expect(trigger).toHaveAttribute('aria-expanded', 'false');
    expect(screen.queryByRole('menuitem', { name: 'Delete item' })).toBeNull();

    await user.click(trigger);
    expect(rowClick).not.toHaveBeenCalled();

    const deleteItem = await screen.findByRole('menuitem', { name: 'Delete item' });
    await user.click(deleteItem);
    expect(onDelete).toHaveBeenCalledOnce();
    expect(rowClick).not.toHaveBeenCalled();
  });

  it('opens on ArrowDown keydown before first click', async () => {
    renderManagementWeb(
      <RowMenu
        items={[
          { label: 'Disable', icon: 'ban', onClick: vi.fn() },
        ]}
      />
    );

    const trigger = screen.getByRole('button', { name: 'Row actions' });
    fireEvent.keyDown(trigger, { key: 'ArrowDown' });
    expect(await screen.findByRole('menuitem', { name: 'Disable' })).toBeVisible();
  });
});
