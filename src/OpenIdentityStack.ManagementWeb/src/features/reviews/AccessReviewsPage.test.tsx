import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { mockApi, resetApiMocks } from '@/test/mock-api';
import { coordinatorPermissions, reviewPermissions } from '@/lib/permissions';
import AccessReviewsPage from './AccessReviewsPage';

vi.mock('@/lib/api', async () => (await import('@/test/mock-api')).apiWithErrorMessage);

const review = { id: 'one', state: 'open', target: 'Finance', scope: 'group', dueAt: 1800000000, total: 1, counts: { undecided: 1 } };
const evidence = {
  source: 'manual', principal: 'Pat', permissions: ['invoice:read'], retained: ['invoice:read'],
  paths: [{ source: 'manual', group: 'Finance', role: 'Clerk' }],
  effects: [{ clientId: 'ledger', permission: 'invoice:read', revision: 1 }],
};
const row = { id: 'row', status: 'undecided', snapshot: evidence, revision: 2 };

beforeEach(() => {
  resetApiMocks();
  mockApi.reviews.list.mockResolvedValue([review]);
  mockApi.reviews.page.mockResolvedValue({ review, total: 1, items: [row] });
  mockApi.reviews.preview.mockResolvedValue({ current: evidence, stale: false });
});

it.each(coordinatorPermissions)('hides coordination without %s even on a deep link', async missing => {
  const permissions = coordinatorPermissions.filter(p => p !== missing);
  renderManagementWeb(<AccessReviewsPage />, { auth: makeAuth({ permissions }), initialEntries: ['/access-reviews?view=manage'] });
  await screen.findByLabelText('My reviews');
  expect(screen.queryByText('Coordinate reviews')).toBeNull();
  expect(mockApi.reviews.list).toHaveBeenCalledWith(false);
  expect(mockApi.applications.getApplications).not.toHaveBeenCalled();
});

async function inspect() {
  const user = userEvent.setup();
  renderManagementWeb(<AccessReviewsPage />, { auth: makeAuth({ permissions: reviewPermissions }) });
  await user.selectOptions(await screen.findByLabelText('My reviews'), 'one');
  await user.click(await screen.findByRole('button', { name: 'Inspect Pat manual' }));
  return user;
}

it('records a justified request without applying the removal', async () => {
  const user = await inspect();
  const request = await screen.findByRole('button', { name: 'Request removal' });
  expect(request).toBeDisabled();
  expect(screen.getAllByText(/Retained through other paths · invoice:read/)).toHaveLength(2);
  await user.type(screen.getByLabelText(/Decision reason/), 'Team changed');
  await user.click(request);
  await waitFor(() => expect(mockApi.reviews.decide).toHaveBeenCalledWith('one', row, 'revoke', 'Team changed'));
  expect(mockApi.reviews.apply).not.toHaveBeenCalled();
});

it('blocks both decisions after a stale preview', async () => {
  mockApi.reviews.preview.mockResolvedValue({ current: null, stale: true });
  await inspect();
  await screen.findByText(/Access changed/);
  expect(screen.queryByRole('button', { name: 'Retain' })).toBeNull();
  expect(screen.queryByRole('button', { name: 'Request removal' })).toBeNull();
});
