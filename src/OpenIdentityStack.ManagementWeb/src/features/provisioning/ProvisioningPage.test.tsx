import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { mockApi, resetApiMocks } from '@/test/mock-api';
import { makeAuth, renderManagementWeb } from '@/test/render';
import ProvisioningPage from './ProvisioningPage';

vi.mock('@/lib/api', async () => (await import('@/test/mock-api')).apiWithErrorMessage);

describe('ProvisioningPage', () => {
  beforeEach(() => {
    resetApiMocks();
    mockApi.provisioning.inventory.mockResolvedValue({
      sources: ['okta-scim'],
      groups: [
        { id: 'eg-1', source: 'okta-scim', externalId: 'ext-1', displayName: 'Engineers', localGroupId: 'tg-1', revision: 2 },
      ],
      targets: [
        { id: 'tg-1', name: 'Platform Engineering' },
        { id: 'tg-2', name: 'Security' },
      ],
    });
    mockApi.provisioning.history.mockResolvedValue({
      lastSuccess: '2026-06-20T12:00:00Z',
      events: [],
    });
    mockApi.provisioning.preview.mockResolvedValue({
      revision: 'rev-1',
      conflict: null,
      permissions: ['users:read'],
      changes: [
        { userId: 'u-1', addGroup: 'tg-2', removeGroup: 'tg-1', added: ['roles:read'], removed: [], retained: ['users:read'] },
        { userId: 'u-2', addGroup: null, removeGroup: 'unknown-id', added: [], removed: [], retained: [] },
      ],
    });
  });

  it('distinguishes an empty source from a search with no matches', async () => {
    mockApi.provisioning.inventory.mockResolvedValue({
      sources: ['Primary', 'Empty'],
      groups: [{ id: 'a', source: 'Primary', externalId: 'eng', displayName: 'Engineering' }],
      targets: [],
    });
    renderManagementWeb(<ProvisioningPage />, { auth: makeAuth() });
    const input = await screen.findByRole('combobox', { name: 'External group' });
    await userEvent.type(input, 'absent');
    expect(await screen.findByText(/No matching groups/)).toBeVisible();
    await userEvent.click(screen.getByRole('button', { name: 'Clear external group search' }));
    expect(await screen.findByText('Engineering · eng')).toBeVisible();
    fireEvent.click(screen.getByRole('combobox', { name: 'Source' }));
    fireEvent.click(await screen.findByText('Empty'));
    expect(screen.getByPlaceholderText('No groups recorded for this source')).toBeDisabled();
  });

  it('resolves local group labels via map lookup and debounces correlation ID filtering', async () => {
    renderManagementWeb(<ProvisioningPage />, { auth: makeAuth() });

    const extInput = await screen.findByRole('combobox', { name: 'External group' });
    fireEvent.click(extInput);
    fireEvent.click(await screen.findByText('Engineers · ext-1'));
    fireEvent.click(await screen.findByRole('button', { name: 'Preview impact' }));

    expect(await screen.findByText('u-1')).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Access changes' })).toHaveFocus();
    expect(screen.getByRole('link', { name: /View user u-1/ })).toHaveAttribute('href', '/users/u-1');
    expect(screen.getByText('Joining groups · 1')).toBeVisible();
    expect(screen.getByText('Leaving groups · 2')).toBeVisible();
    expect(screen.getByText('Users losing permissions · 0')).toBeVisible();
    const table = within(screen.getByRole('table'));
    expect(table.getByText('Security')).toBeInTheDocument();
    expect(table.getByText('Platform Engineering')).toBeInTheDocument();
    expect(table.getByText('Platform Engineering')).toHaveAttribute('data-label', 'Leave');
    expect(table.getByText('roles:read')).toHaveAttribute('data-label', 'Added');
    expect(table.getByText('None')).toBeInTheDocument();
    expect(table.getByText('unknown-id')).toBeInTheDocument();

    const corrInput = screen.getByLabelText('Correlation ID');
    fireEvent.change(corrInput, { target: { value: '  corr-99  ' } });
    await waitFor(() =>
      expect(mockApi.provisioning.history).toHaveBeenCalledWith('okta-scim', 'corr-99')
    );
    expect(await screen.findByText('No events match this correlation ID.')).toBeVisible();
    expect(corrInput).toHaveAccessibleDescription(/X-Correlation-ID/);
    fireEvent.click(screen.getByRole('button', { name: 'Clear history filter' }));
    expect(corrInput).toHaveValue('');
    expect(corrInput).toHaveFocus();
    expect(await screen.findByText('No events are available for this source.')).toBeVisible();
  });

  it('keeps preview identifiers unlinked without user read permission', async () => {
    renderManagementWeb(<ProvisioningPage />, { auth: makeAuth({ permissions: [] }) });
    fireEvent.click(await screen.findByRole('combobox', { name: 'External group' }));
    fireEvent.click(await screen.findByText('Engineers · ext-1'));
    fireEvent.click(screen.getByRole('button', { name: 'Preview impact' }));
    expect(await screen.findByText('u-1')).toBeVisible();
    expect(screen.queryByRole('link', { name: /View user/ })).toBeNull();
  });

  it('offers refresh instead of selectors until inventory is available', async () => {
    mockApi.provisioning.inventory.mockRejectedValueOnce(new Error('Offline'));
    renderManagementWeb(<ProvisioningPage />, { auth: makeAuth() });
    expect(await screen.findByText('Could not load directory sources')).toBeVisible();
    expect(screen.queryByRole('combobox')).not.toBeInTheDocument();
    expect(screen.queryByText(/Select a source/)).not.toBeInTheDocument();
    expect(mockApi.provisioning.history).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'Refresh' }));
    expect(await screen.findByRole('combobox', { name: 'Source' })).toHaveValue('okta-scim');
    expect(screen.getByRole('combobox', { name: 'External group' })).toBeEnabled();
  });

  it('distinguishes an empty inventory from a failed load', async () => {
    mockApi.provisioning.inventory.mockResolvedValue({ sources: [], groups: [], targets: [] });
    renderManagementWeb(<ProvisioningPage />, { auth: makeAuth() });
    expect(await screen.findByText('No directory sources recorded.')).toBeVisible();
    expect(screen.queryByRole('combobox')).not.toBeInTheDocument();
    expect(mockApi.provisioning.history).not.toHaveBeenCalled();
  });

  it('does not describe failed synchronization history as empty', async () => {
    mockApi.provisioning.history.mockRejectedValueOnce(new Error('Offline'));
    renderManagementWeb(<ProvisioningPage />, { auth: makeAuth() });
    expect(await screen.findByText('History unavailable')).toBeVisible();
    expect(screen.queryByText('No successful synchronization recorded.')).not.toBeInTheDocument();
    expect(screen.queryByText('No events are available for this source.')).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    expect(await screen.findByText('No events are available for this source.')).toBeVisible();
  });

  it('discards a pending debounced correlation ID when switching sources', async () => {
    mockApi.provisioning.inventory.mockResolvedValue({
      sources: ['okta-scim', 'entra-scim'],
      groups: [],
      targets: [],
    });
    renderManagementWeb(<ProvisioningPage />, { auth: makeAuth() });
    await waitFor(() => expect(mockApi.provisioning.history).toHaveBeenCalledWith('okta-scim', ''));

    fireEvent.change(screen.getByLabelText('Correlation ID'), { target: { value: 'stale-corr' } });
    const sourceInput = screen.getByRole('combobox', { name: 'Source' });
    fireEvent.click(sourceInput);
    fireEvent.click(await screen.findByText('entra-scim'));

    expect(screen.getByLabelText('Correlation ID')).toHaveValue('');
    await act(async () => { await new Promise((resolve) => setTimeout(resolve, 350)); });
    expect(mockApi.provisioning.history).not.toHaveBeenCalledWith('entra-scim', 'stale-corr');
  });
});
