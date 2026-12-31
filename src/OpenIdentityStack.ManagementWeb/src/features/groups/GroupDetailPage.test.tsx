import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route, Routes, useNavigate } from 'react-router';
import { beforeEach, expect, it, vi } from 'vitest';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { mockApi, mockTwoRolePages, page, resetApiMocks } from '@/test/mock-api';
import { GroupDetailPage } from './GroupDetailPage';
import { GroupsPage } from './GroupsPage';
import { ApprovalContext } from '@/components/approval-context';

vi.mock('@/lib/api', async () => (await import('@/test/mock-api')).apiWithErrorMessage);

beforeEach(() => {
  resetApiMocks();
  mockApi.groups.getGroup.mockResolvedValue({
    id: 'g1', name: 'Engineering', description: null, createdAt: '2026-06-01T00:00:00Z',
  });
  mockApi.groups.getGroupMembers.mockResolvedValue(page([]));
  mockApi.groups.getGroupMappings.mockResolvedValue(page([]));
});

it('distinguishes missing group totals from confirmed zeroes', async () => {
  mockApi.groups.getGroups.mockResolvedValue(page([
    { id: 'g1', name: 'Engineering' },
    { id: 'g2', name: 'Empty', memberCount: 0, mappingCount: 0 },
  ]));
  renderManagementWeb(<GroupsPage />, { auth: makeAuth(), initialEntries: ['/groups'] });
  expect(await screen.findByRole('link', { name: 'View members of Engineering' })).toHaveAttribute('href', '/groups/g1');
  expect(screen.getByRole('link', { name: 'View mappings of Engineering' })).toHaveAttribute('href', '/groups/g1?tab=mappings');
  expect(screen.getAllByText('0')).toHaveLength(2);
});

it('keeps focus and the group name after cancelling a discard and unregisters a discarded draft', async () => {
  const user = userEvent.setup();
  mockApi.groups.getGroups.mockResolvedValue(page([]));
  renderManagementWeb(<GroupsPage />, { auth: makeAuth() });
  await user.click(screen.getByRole('button', { name: 'Create group' }));
  const field = screen.getByLabelText(/Group name/);
  await user.type(field, 'Finance');
  expect(window.dispatchEvent(new Event('beforeunload', { cancelable: true }))).toBe(false);
  await user.keyboard('{Escape}');
  const warning = await screen.findByRole('dialog', { name: 'Discard group draft?' });
  await user.click(within(warning).getByRole('button', { name: 'Cancel' }));
  await waitFor(() => expect(field).toHaveFocus());
  expect(field).toHaveValue('Finance');
  await user.click(screen.getByRole('button', { name: 'Cancel' }));
  await user.click(await screen.findByRole('button', { name: 'Discard draft' }));
  expect(window.dispatchEvent(new Event('beforeunload', { cancelable: true }))).toBe(true);
  expect(screen.queryByRole('dialog')).toBeNull();
});

it('protects the member review and group settings together on browser Back', async () => {
  function HistoryBack() {
    const navigate = useNavigate();
    return <button onClick={() => void navigate(-1)}>Browser Back</button>;
  }
  const user = userEvent.setup();
  mockApi.users.getUsers.mockResolvedValue(page([{ id: 'a', displayName: 'Ada', email: 'ada@example.org' }]));
  renderManagementWeb(<><HistoryBack /><Routes>
    <Route path="/groups/:groupId" element={<GroupDetailPage />} />
    <Route path="/groups" element={<p>Directory</p>} />
  </Routes></>, { auth: makeAuth(), initialEntries: ['/groups', '/groups/g1?tab=settings'] });
  await user.type(await screen.findByLabelText('Group name'), ' team');
  await user.click(screen.getByRole('button', { name: 'Add members' }));
  await user.click(await screen.findByRole('checkbox', { name: /Add Ada/ }));
  await user.click(screen.getByRole('button', { name: 'Review (1)' }));
  const back = screen.getByText('Browser Back');
  fireEvent.click(back);
  expect(await screen.findByRole('dialog', { name: 'Discard unsaved group and dialog changes?' })).toBeVisible();
  await user.keyboard('{Escape}');
  await waitFor(() => expect(screen.getAllByRole('dialog')).toHaveLength(1));
  expect(screen.getByRole('checkbox', { name: /Add Ada/ })).toBeChecked();
  expect(screen.getByLabelText('Group name')).toHaveValue('Engineering team');
  fireEvent.click(back);
  await user.click(await screen.findByRole('button', { name: 'Discard and leave' }));
  expect(await screen.findByText('Directory')).toBeVisible();
  expect(window.dispatchEvent(new Event('beforeunload', { cancelable: true }))).toBe(true);
});

it('preserves long claim values and removes only the chosen mapping', async () => {
  const value = 'group:' + 'test'.repeat(30);
  mockApi.groups.getGroupMappings.mockResolvedValue({ items: [{ id: 'm1', type: 'Claim', value }] });
  renderManagementWeb(<Routes><Route path="/groups/:groupId" element={<GroupDetailPage />} /></Routes>,
    { auth: makeAuth(), initialEntries: ['/groups/g1'] });
  await userEvent.click(await screen.findByRole('tab', { name: /Mappings/ }));
  expect(await screen.findByText(value)).toBeVisible();
  await userEvent.click(screen.getByRole('button', { name: 'Remove' }));
  const review = await screen.findByRole('dialog', { name: 'Remove mapping' });
  expect(review).toHaveTextContent(value);
  expect(review).toHaveTextContent('Engineering');
  expect(mockApi.groups.removeGroupMapping).not.toHaveBeenCalled();
  await userEvent.click(within(review).getByRole('button', { name: 'Remove mapping' }));
  expect(mockApi.groups.removeGroupMapping).toHaveBeenCalledWith('g1', 'm1');
});

it('keeps unsaved group settings while inspecting the mapping impact and cancelling', async () => {
  mockApi.groups.getGroupMappings.mockResolvedValue({ items: [{ id: 'm1', type: 'Role', value: 'r1' }] });
  mockApi.roles.getRoles.mockResolvedValue(page([{ id: 'r1', name: 'ops', displayName: 'Operator' }]));
  mockApi.roles.previewImpact.mockResolvedValue({ totalCount: 0, users: [] });
  renderManagementWeb(<Routes><Route path="/groups/:groupId" element={<GroupDetailPage />} /></Routes>,
    { auth: makeAuth(), initialEntries: ['/groups/g1'] });
  await userEvent.click(await screen.findByRole('tab', { name: 'Settings' }));
  await userEvent.type(screen.getByLabelText('Group name'), ' team');
  await userEvent.click(screen.getByRole('tab', { name: /Mappings/ }));
  expect(await screen.findByText('Operator (ops)')).toBeVisible();
  await userEvent.click(screen.getByRole('button', { name: 'Remove' }));
  expect(await screen.findByRole('dialog')).toHaveTextContent('Remove the role mapping Operator (ops)');
  expect(await screen.findByText(/No active users/)).toBeVisible();
  expect(mockApi.roles.previewImpact).toHaveBeenCalledWith('g1', 'remove-mapping', 'm1', 1);
  await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));
  expect(mockApi.groups.removeGroupMapping).not.toHaveBeenCalled();
  await userEvent.click(screen.getByRole('link', { name: 'Back to groups' }));
  const warning = await screen.findByRole('dialog');
  expect(warning).toHaveTextContent('Discard unsaved group changes?');
  await userEvent.click(within(warning).getByText('Cancel'));
  await userEvent.click(screen.getByRole('tab', { name: 'Settings' }));
  expect(screen.getByLabelText('Group name')).toHaveValue('Engineering team');
});

it('clears the group exit guard after a successful delete', async () => {
  renderManagementWeb(<Routes>
    <Route path="/groups/:groupId" element={<GroupDetailPage />} />
    <Route path="/groups" element={<p>Group list</p>} />
  </Routes>, { auth: makeAuth(), initialEntries: ['/groups/g1'] });
  await userEvent.click(await screen.findByRole('tab', { name: 'Settings' }));
  await userEvent.type(screen.getByLabelText('Group name'), ' team');
  await userEvent.click(screen.getByRole('button', { name: 'Delete group' }));
  await userEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Delete group' }));
  expect(await screen.findByText('Group list')).toBeVisible();
});

it('keeps failures local to members and mappings and retries each read', async () => {
  mockApi.groups.getGroupMembers.mockRejectedValueOnce(new Error('Members offline'));
  mockApi.groups.getGroupMappings.mockRejectedValueOnce(new Error('Mappings offline'));
  renderManagementWeb(<GroupDetailPage />, { auth: makeAuth() });
  expect(await screen.findByText('Members unavailable')).toBeVisible();
  expect(screen.getByRole('button', { name: 'Add members' })).toBeDisabled();
  await userEvent.click(screen.getByRole('button', { name: 'Retry' }));
  expect(await screen.findByText('No members')).toBeInTheDocument();
  await userEvent.click(screen.getByRole('tab', { name: /Mappings/ }));
  expect(await screen.findByText('Mappings unavailable')).toBeVisible();
  expect(screen.queryByText('Add mapping')).not.toBeInTheDocument();
  await userEvent.click(screen.getByRole('button', { name: 'Retry' }));
  expect(await screen.findByText('No mappings configured.')).toBeVisible();
});

it('retains membership management without directory navigation when users:read is absent', async () => {
  mockApi.groups.getGroupMembers.mockResolvedValue({ items: [{ userId: 'u1', displayName: 'Ada', email: 'ada@example.org' }] });
  renderManagementWeb(<GroupDetailPage />, { auth: makeAuth({ permissions: ['groups:read', 'groups:manage-members'] }) });
  expect(await screen.findByText('Ada')).toBeVisible();
  expect(screen.queryByRole('link', { name: /Open Ada/ })).not.toBeInTheDocument();
  expect(screen.queryByText('Add members')).not.toBeInTheDocument();
  expect(screen.getByText(/Directory read permission/)).toBeVisible();
  await userEvent.click(screen.getByRole('button', { name: /Row actions for ada/ }));
  await userEvent.click(await screen.findByRole('menuitem', { name: 'Remove from group' }));
  expect(await screen.findByRole('dialog')).toHaveTextContent(/Ada.*ada@example.org.*Engineering.*lose access/);
  expect(mockApi.groups.removeMemberFromGroup).not.toHaveBeenCalled();
  await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));
  expect(mockApi.groups.removeMemberFromGroup).not.toHaveBeenCalled();
  expect(mockApi.users.getUsers).not.toHaveBeenCalled();
});

it('disables previous matches immediately while searching for another member', async () => {
  mockApi.users.getUsers.mockResolvedValueOnce(page([{ id: 'u1', displayName: 'Ada', email: 'ada@example.org' }]))
    .mockResolvedValue(page([]));
  renderManagementWeb(<GroupDetailPage />, { auth: makeAuth() });
  await userEvent.click(await screen.findByRole('button', { name: 'Add members' }));
  const add = await screen.findByRole('checkbox', { name: 'Add Ada (ada@example.org)' });
  await userEvent.type(screen.getByLabelText('Search users'), 'Bob');
  expect(add).toBeDisabled();
  expect(await screen.findByText('No users match your search.')).toBeVisible();
});

it('keeps checked users across pages and excludes existing members from the review', async () => {
  const member = { id: 'm', displayName: 'Max', email: 'max@example.org' };
  mockApi.groups.getGroupMembers.mockResolvedValue({ items: [{ ...member, userId: 'm' }] });
  mockApi.users.getUsers.mockResolvedValueOnce(page([
    member, { id: 'a', displayName: 'Ada', email: 'ada@example.org' },
  ], { totalCount: 9, totalPages: 2 })).mockResolvedValue(page([
    { id: 'b', displayName: 'Bob', email: 'bob@example.org' },
  ], { page: 2, totalCount: 9, totalPages: 2 }));
  renderManagementWeb(<GroupDetailPage />, { auth: makeAuth() });
  await userEvent.click(await screen.findByRole('button', { name: 'Add members' }));
  expect(await screen.findByRole('checkbox', { name: /Already a member Max/ })).toBeDisabled();
  expect(screen.getByText(/9 users · Page 1 of 2/)).toBeVisible();
  await userEvent.click(screen.getByRole('checkbox', { name: /Add Ada/ }));
  await userEvent.click(screen.getByRole('button', { name: 'Next page' }));
  await userEvent.click(await screen.findByRole('checkbox', { name: /Add Bob/ }));
  await userEvent.click(screen.getByRole('button', { name: 'Review (2)' }));
  expect(screen.getByRole('checkbox', { name: /Add Ada/ })).toBeChecked();
  expect(screen.getByRole('checkbox', { name: /Add Bob/ })).toBeChecked();
  expect(mockApi.users.getUserGroups).not.toHaveBeenCalled();
  await userEvent.keyboard('{Tab} ');
  expect(screen.getByRole('checkbox', { name: /Add Bob/ })).toHaveFocus();
  await userEvent.keyboard(' ');
  await waitFor(() => expect(screen.getByLabelText('Search users')).toHaveFocus());
});

it('checks off-page memberships and keeps candidates disabled until a failed check succeeds', async () => {
  mockApi.groups.getGroupMembers.mockResolvedValue({ items: [], nextPageToken: 'next' });
  mockApi.users.getUsers.mockResolvedValue(page([
    { id: 'a', displayName: 'Ada', email: 'ada@example.org' },
    { id: 'b', displayName: 'Bob', email: 'bob@example.org' },
  ]));
  mockApi.users.getUserGroups.mockResolvedValueOnce([{ id: 'g1' }]).mockRejectedValueOnce(new Error('Offline')).mockResolvedValue([]);
  renderManagementWeb(<GroupDetailPage />, { auth: makeAuth() });
  await userEvent.click(await screen.findByRole('button', { name: 'Add members' }));
  expect(await screen.findByRole('checkbox', { name: /Already a member Ada/ })).toBeDisabled();
  const bob = screen.getByRole('checkbox', { name: /Add Bob/ });
  expect(bob).toBeDisabled();
  await userEvent.click(await screen.findByRole('button', { name: 'Retry membership check' }));
  await waitFor(() => expect(bob).toBeEnabled());
});

it('keeps sign-in available at review and protects selections from accidental dismissal', async () => {
  const approval = { controls: null, reauthenticate: vi.fn(), register: vi.fn(), authenticatedAt: 1 };
  mockApi.users.getUsers.mockResolvedValue(page([{ id: 'a', displayName: 'Ada', email: 'ada@example.org' }]));
  renderManagementWeb(<ApprovalContext.Provider value={approval}><GroupDetailPage /></ApprovalContext.Provider>, { auth: makeAuth() });
  await userEvent.click(await screen.findByRole('button', { name: 'Add members' }));
  await userEvent.click(await screen.findByRole('checkbox', { name: /Add Ada/ }));
  await userEvent.click(screen.getByRole('button', { name: 'Review (1)' }));
  expect(screen.getByText(/These users will receive access/)).toHaveFocus();
  await userEvent.keyboard('{Enter}{Tab}');
  expect(screen.getByRole('checkbox', { name: /Add Ada/ })).toHaveFocus();
  expect(screen.getByRole('button', { name: 'Sign in again' })).toBeVisible();
  expect(screen.getByText(/sign in again and submit within five minutes/)).toBeVisible();
  await userEvent.keyboard('{Escape}');
  const confirm = await screen.findByRole('dialog', { name: 'Discard selected members?' });
  await userEvent.click(within(confirm).getByRole('button', { name: 'Cancel' }));
  expect(screen.getByRole('checkbox', { name: /Add Ada/ })).toBeChecked();
  expect(mockApi.groups.addMemberToGroup).not.toHaveBeenCalled();
});

it('reviews selected members and retries only the person whose addition failed', async () => {
  mockApi.users.getUsers.mockResolvedValue(page([
    { id: 'a', displayName: 'Ada', email: 'ada@example.org' },
    { id: 'b', displayName: 'Bob', email: 'bob@example.org' },
  ]));
  let approve!: () => void;
  const firstApproval = new Promise<void>(resolve => { approve = resolve; });
  mockApi.groups.addMemberToGroup.mockReturnValueOnce(firstApproval).mockRejectedValueOnce(new Error('Could not add Bob'));
  renderManagementWeb(<GroupDetailPage />, { auth: makeAuth() });
  await userEvent.click(await screen.findByRole('button', { name: 'Add members' }));
  await userEvent.click(await screen.findByRole('checkbox', { name: 'Add Ada (ada@example.org)' }));
  await userEvent.click(screen.getByRole('checkbox', { name: 'Add Bob (bob@example.org)' }));
  await userEvent.click(screen.getByRole('button', { name: 'Review (2)' }));
  expect(screen.getByRole('dialog')).toHaveTextContent('Engineering');
  expect(mockApi.groups.addMemberToGroup).not.toHaveBeenCalled();
  await userEvent.click(screen.getByRole('button', { name: 'Add 2 members' }));
  await waitFor(() => expect(mockApi.groups.addMemberToGroup.mock.calls).toEqual([['g1', 'a']]));
  approve();
  expect(await screen.findByText('Could not add Bob')).toBeVisible();
  expect(screen.queryByText('ada@example.org')).toBeNull();
  await userEvent.click(screen.getByRole('button', { name: 'Retry (1)' }));
  await waitFor(() => expect(mockApi.groups.addMemberToGroup.mock.calls).toEqual([['g1', 'a'], ['g1', 'b'], ['g1', 'b']]));
});

it('allows claim mappings without reading roles', async () => {
  mockApi.groups.getGroupMappings.mockResolvedValue({ items: [{ id: 'm1', type: 'Role', value: 'r1' }] });
  renderManagementWeb(<Routes><Route path="/groups/:groupId" element={<GroupDetailPage />} /></Routes>,
    { auth: makeAuth({ permissions: ['groups:read', 'groups:write'] }), initialEntries: ['/groups/g1'] });
  await userEvent.click(await screen.findByRole('tab', { name: /Mappings/ }));
  expect(await screen.findByText('r1')).toBeVisible();
  await userEvent.click(screen.getByRole('button', { name: 'Add mapping' }));
  const dialog = within(screen.getByRole('dialog'));
  expect(dialog.getByText(/roles:read/)).toBeVisible();
  const submit = dialog.getByRole('button', { name: 'Add mapping' });
  expect(submit).toBeDisabled();
  await userEvent.type(dialog.getByPlaceholderText('group:engineering'), 'group:team');
  await userEvent.click(submit);
  expect(mockApi.groups.addGroupMapping).toHaveBeenCalledWith('g1', { type: 'Claim', value: 'group:team' }, undefined);
  expect(mockApi.roles.getRoles).not.toHaveBeenCalled();
});

it('distinguishes a mapping role lookup failure from an empty catalog', async () => {
  mockApi.roles.getRoles.mockRejectedValueOnce(new Error('Offline')).mockResolvedValue(page([]));
  renderManagementWeb(<GroupDetailPage />, { auth: makeAuth() });
  await userEvent.click(await screen.findByRole('tab', { name: /Mappings/ }));
  await userEvent.click(screen.getByRole('button', { name: 'Add mapping' }));
  expect(await screen.findByText('Could not load roles')).toBeVisible();
  await userEvent.click(screen.getByRole('button', { name: 'Retry' }));
  expect(await screen.findByText('No roles are available to map.')).toBeVisible();
  expect(within(screen.getByRole('dialog')).getByRole('button', { name: 'Add mapping' })).toBeDisabled();
});

it('previews a role mapping without submitting the open group form', async () => {
  const user = userEvent.setup();
  mockApi.roles.getRoles.mockResolvedValue(page([
    { id: 'r1', name: 'reviewer', displayName: 'Reviewer', isActive: true },
    { id: 'r2', name: 'audit-reviewer', displayName: 'Reviewer', isActive: true },
  ]));
  mockApi.roles.previewImpact.mockResolvedValue({ totalCount: 1, users: [
    { id: 'alice', displayName: 'Alice', email: 'alice@example.com', permissions: ['orders:invoice:read'] },
  ] });
  renderManagementWeb(
    <Routes><Route path="/groups/:groupId" element={<GroupDetailPage />} /></Routes>,
    { auth: makeAuth(), initialEntries: ['/groups/g1'] }
  );
  await user.click(await screen.findByRole('tab', { name: /mappings/i }));
  await user.click(screen.getByRole('button', { name: 'Add mapping' }));
  await user.click(await screen.findByPlaceholderText('Select a role'));
  expect(await screen.findByRole('option', { name: 'Reviewer (audit-reviewer)' })).toBeVisible();
  await user.click(screen.getByRole('option', { name: 'Reviewer (reviewer)' }));
  expect(within(screen.getByRole('dialog')).getByRole('button', { name: 'Add mapping' })).toHaveAccessibleDescription('Map this group to Reviewer (reviewer)');
  await user.keyboard('{Escape}');
  const warning = await screen.findByRole('dialog', { name: 'Discard mapping draft?' });
  await user.click(within(warning).getByRole('button', { name: 'Cancel' }));
  expect(screen.getByPlaceholderText('Select a role')).toHaveValue('Reviewer (reviewer)');
  await user.click(screen.getByRole('button', { name: /Preview impact.*Reviewer \(reviewer\)/ }));
  expect(await screen.findByText('orders:invoice:read')).toBeVisible();
  expect(screen.getAllByRole('dialog')).toHaveLength(1);
  expect(screen.getByText('alice@example.com')).toBeVisible();
  expect(mockApi.roles.previewImpact).toHaveBeenCalledWith('g1', 'add-mapping', 'r1', 1);
  expect(mockApi.groups.addGroupMapping).not.toHaveBeenCalled();
});

it('maps a group to a role beyond the first page of available roles', async () => {
  const user = userEvent.setup();
  mockTwoRolePages();
  mockApi.groups.addGroupMapping.mockResolvedValue(undefined);
  renderManagementWeb(
    <Routes><Route path="/groups/:groupId" element={<GroupDetailPage />} /></Routes>,
    { auth: makeAuth(), initialEntries: ['/groups/g1'] }
  );

  await user.click(await screen.findByRole('tab', { name: /mappings/i }));
  await user.click(screen.getByRole('button', { name: 'Add mapping' }));
  await user.type(await screen.findByPlaceholderText('Select a role'), 'Role 100');
  await user.click(await screen.findByRole('option', { name: 'Role 100 (role-100)' }));
  await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Add mapping' }));

  await waitFor(() => expect(mockApi.groups.addGroupMapping).toHaveBeenCalledWith('g1', { type: 'Role', value: 'role-100' }, 'Role 100 (role-100)'));
});
