import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route, Routes } from 'react-router';
import { expect, it, vi } from 'vitest';
import { mockApi, page } from '@/test/mock-api';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { GroupsPage } from './GroupsPage';
import { GroupDetailPage } from './GroupDetailPage';

vi.mock('@/lib/api', async () => (await import('@/test/mock-api')).apiWithErrorMessage);

it('keeps the directory reachable during a failure and restores search and focus after retry', async () => {
  const group = { id: 'g1', name: 'Support', memberCount: 0, createdAt: '2026-06-01T00:00:00Z' };
  mockApi.groups.getGroups.mockResolvedValue(page([group]));
  mockApi.groups.getGroup.mockRejectedValueOnce(new Error('Offline')).mockResolvedValue(group);
  mockApi.groups.getGroupMembers.mockResolvedValue(page([]));
  mockApi.groups.getGroupMappings.mockResolvedValue([]);
  const user = userEvent.setup();
  renderManagementWeb(<Routes>
    <Route path="/groups" element={<GroupsPage />} />
    <Route path="/groups/:groupId" element={<GroupDetailPage />} />
  </Routes>, { auth: makeAuth(), initialEntries: ['/groups'] });
  await user.type(await screen.findByLabelText('Search groups'), 'sup');
  await waitFor(() => expect(mockApi.groups.getGroups).toHaveBeenCalledWith(expect.objectContaining({ search: 'sup' })));
  await user.click(screen.getByRole('link', { name: 'Open Support' }));
  expect(await screen.findByRole('heading', { name: 'Group details' })).toHaveFocus();
  expect(screen.getByRole('link', { name: 'Back to groups' })).toBeVisible();
  await user.click(screen.getByRole('button', { name: 'Retry' }));
  expect(await screen.findByRole('heading', { name: 'Support' })).toHaveFocus();
  await user.click(screen.getByRole('link', { name: 'Back to groups' }));
  expect(await screen.findByLabelText('Search groups')).toHaveValue('sup');
  expect(await screen.findByRole('link', { name: 'Open Support' })).toHaveFocus();
});
