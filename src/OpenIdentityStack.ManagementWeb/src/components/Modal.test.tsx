import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { expect, it } from 'vitest';
import { renderManagementWeb } from '@/test/render';
import { Modal } from './Modal';

function Sample() {
  const [open, setOpen] = useState(false);
  return <>
    <button onClick={() => setOpen(true)}>Review</button>
    {open && <Modal opened title="Review change" onClose={() => setOpen(false)}>
      <button data-autofocus>Cancel</button>
    </Modal>}
  </>;
}

it('restores keyboard focus when Escape unmounts a dialog', async () => {
  const user = userEvent.setup();
  renderManagementWeb(<Sample />);
  const trigger = screen.getByRole('button', { name: 'Review' });
  trigger.focus();
  await user.keyboard('{Enter}');
  await waitFor(() => expect(screen.getByRole('button', { name: 'Cancel' })).toHaveFocus());
  await user.keyboard('{Escape}');
  await waitFor(() => expect(trigger).toHaveFocus());
});
