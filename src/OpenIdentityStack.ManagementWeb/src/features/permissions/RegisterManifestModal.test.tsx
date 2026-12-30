import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import { Route, Routes } from 'react-router';
import { mockApi, page, resetApiMocks } from '@/test/mock-api';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { RegisterManifestModal } from './RegisterManifestModal';
import { PermissionsPage } from './PermissionsPage';

vi.mock('@/lib/api', async () => ({
  api: (await import('@/test/mock-api')).mockApi,
  getApiErrorMessage: (error: unknown) => String(error),
}));

const groupId = 'a2a82c2e-60ae-401d-a738-2ab4b6ba843b';
const registry = mockApi.applicationPermissions;

beforeEach(resetApiMocks);

it('opens a saved manifest without a discard warning', async () => {
  const user = userEvent.setup();
  registry.getRegisteredApplications.mockResolvedValue(page([]));
  registry.importPermissionManifestFromEndpoint.mockResolvedValue({ id: 'orders' });
  renderManagementWeb(<Routes>
    <Route path="/" element={<PermissionsPage />} />
    <Route path="/application-permissions/orders" element={<p>Registered orders</p>} />
  </Routes>, { auth: makeAuth() });
  await user.click(screen.getByRole('button', { name: 'Register permission manifest' }));
  await user.type(screen.getByLabelText(/Manifest endpoint/), 'https://api.example.org/.well-known/permissions');
  await user.click(screen.getByRole('button', { name: 'Import manifest' }));
  expect(await screen.findByText('Registered orders')).toBeVisible();
});

function open(permissions = ['*']) {
  const onClose = vi.fn();
  renderManagementWeb(<RegisterManifestModal onClose={onClose} />, { auth: makeAuth({ permissions }) });
  return { user: userEvent.setup(), onClose };
}

it('focuses the first invalid field, including after switching registration methods', async () => {
  const { user } = open();
  await user.click(screen.getByRole('button', { name: 'Import manifest' }));
  await waitFor(() => expect(screen.getByLabelText(/Manifest endpoint/)).toHaveFocus());
  expect(screen.getByText(/https:\/\/api\.example\.com\/\.well-known\/permissions/)).toBeVisible();
  expect(registry.importPermissionManifestFromEndpoint).not.toHaveBeenCalled();
  await user.click(screen.getByText('Register manually'));
  await user.click(screen.getByRole('button', { name: 'Add permission' }));
  await user.click(screen.getByRole('button', { name: 'Register permission manifest' }));
  await waitFor(() => expect(screen.getByLabelText(/Application ID/)).toHaveFocus());
  expect(screen.getByLabelText(/Application ID/)).toHaveAccessibleDescription(/lowercase/);
});

it('requires a key for every started row, preserves the entries and skips only blank rows', async () => {
  const { user, onClose } = open();
  mockApi.groups.getGroup.mockResolvedValue({ id: groupId, name: 'Finance' });
  registry.registerPermissionManifest.mockResolvedValue({ id: 'app' });
  await user.click(screen.getByText('Register manually'));
  await user.type(screen.getByLabelText(/Application ID/), 'orders');
  await user.type(screen.getByLabelText(/Display name/), 'Orders');
  await user.click(screen.getByLabelText(/Owner ID/));
  await user.paste(groupId);
  expect(await screen.findByText('Finance')).toBeVisible();
  expect(screen.getByRole('status')).toHaveTextContent(groupId);
  await user.type(screen.getByLabelText('Permission key 1'), 'orders:read');
  const add = screen.getByRole('button', { name: 'Add permission' });
  await user.click(add);
  await user.type(screen.getByLabelText('Permission name 2'), 'Write orders');
  await user.click(add);
  await user.type(screen.getByLabelText('Permission category 3'), 'Finance');
  const submit = screen.getByRole('button', { name: 'Register permission manifest' });
  await user.click(submit);
  const second = screen.getByLabelText('Permission key 2');
  await waitFor(() => expect(second).toHaveFocus());
  expect(second).toHaveAccessibleDescription(/Enter a permission key/);
  expect(screen.getByLabelText('Permission key 3')).toHaveAccessibleDescription(/Enter a permission key/);
  expect(registry.registerPermissionManifest).not.toHaveBeenCalled();
  await user.type(second, 'orders:write');
  await user.clear(screen.getByLabelText('Permission category 3'));
  await user.click(submit);
  await waitFor(() => expect(onClose).toHaveBeenCalledOnce());
  expect(registry.registerPermissionManifest).toHaveBeenCalledWith({
    ownerType: 'group', ownerId: groupId,
    manifest: {
      schemaVersion: '1.0.0', application: { id: 'orders', displayName: 'Orders', version: '1.0.0' },
      permissions: [
        { key: 'orders:read', displayName: 'orders:read', category: null },
        { key: 'orders:write', displayName: 'Write orders', category: null },
      ],
    },
  });
});

it('explains directory IDs without looking up an owner without permission', async () => {
  const { user } = open(['application-permissions:write']);
  await user.click(screen.getByText('Register manually'));
  await user.click(screen.getByLabelText(/Owner ID/));
  await user.paste(groupId);
  expect(screen.getByRole('status')).toHaveTextContent(/Verify the ID independently.*UUID/);
  expect(mockApi.groups.getGroup).not.toHaveBeenCalled();
  expect(screen.queryByRole('combobox', { name: 'Find group' })).toBeNull();
  expect(mockApi.groups.getGroups).not.toHaveBeenCalled();
});

it('searches only the authorized directory and clears a group ID when switching to a user', async () => {
  const { user } = open(['application-permissions:write', 'groups:read']);
  mockApi.groups.getGroups.mockResolvedValue(page([{ id: groupId, name: 'Finance' }]));
  mockApi.groups.getGroup.mockResolvedValue({ id: groupId, name: 'Finance' });
  await user.click(screen.getByText('Register manually'));
  expect(mockApi.groups.getGroups).not.toHaveBeenCalled();
  await user.type(screen.getByRole('combobox', { name: 'Find group' }), 'fin');
  await user.click(await screen.findByRole('option', { name: /Finance.*a2a82c2e/ }));
  expect(mockApi.groups.getGroups).toHaveBeenLastCalledWith(expect.objectContaining({ search: 'fin' }));
  expect(screen.getByLabelText(/Owner ID/)).toHaveValue(groupId);
  await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('Finance'));
  await user.click(screen.getByRole('combobox', { name: 'Owner type' }));
  await user.click(await screen.findByRole('option', { name: 'User' }));
  expect(screen.getByLabelText(/Owner ID/)).toHaveValue('');
  expect(screen.queryByRole('combobox', { name: 'Find user' })).toBeNull();
  expect(mockApi.users.getUsers).not.toHaveBeenCalled();
  expect(mockApi.users.getUser).not.toHaveBeenCalled();
});

it('dismisses cleanly with Escape until the user enters data', async () => {
  const { user, onClose } = open();
  await user.click(screen.getByText('Register manually'));
  await user.keyboard('{Escape}');
  expect(onClose).toHaveBeenCalledOnce();
});

it('keeps the draft after canceling a dismissal and closes after an explicit discard', async () => {
  const { user, onClose } = open();
  await user.click(screen.getByText('Register manually'));
  await user.click(screen.getByRole('button', { name: 'Add permission' }));
  await user.type(screen.getByLabelText('Permission name 2'), 'Write');
  await user.keyboard('{Escape}');
  const review = within(await screen.findByRole('dialog', { name: /Discard manifest draft/ }));
  expect(onClose).not.toHaveBeenCalled();
  await user.click(review.getByRole('button', { name: 'Cancel' }));
  expect(screen.getByLabelText('Permission name 2')).toHaveValue('Write');
  await user.click(within(screen.getByRole('dialog', { name: 'Register permission manifest' })).getByRole('button', { name: 'Cancel' }));
  await user.click(await screen.findByRole('button', { name: 'Discard draft' }));
  expect(onClose).toHaveBeenCalledOnce();
});
