import { fireEvent, screen, waitFor, within } from '@testing-library/react';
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

  it('resolves local group labels via map lookup and debounces correlation ID filtering', async () => {
    renderManagementWeb(<ProvisioningPage />, { auth: makeAuth() });

    const extInput = await screen.findByRole('combobox', { name: 'External group' });
    fireEvent.click(extInput);
    fireEvent.click(await screen.findByText('Engineers · ext-1'));
    fireEvent.click(await screen.findByRole('button', { name: 'Preview impact' }));

    expect(await screen.findByText('u-1')).toBeInTheDocument();
    const table = within(screen.getByRole('table'));
    expect(table.getByText('Security')).toBeInTheDocument();
    expect(table.getByText('Platform Engineering')).toBeInTheDocument();
    expect(table.getByText('None')).toBeInTheDocument();
    expect(table.getByText('unknown-id')).toBeInTheDocument();

    const corrInput = screen.getByLabelText('Correlation ID');
    fireEvent.change(corrInput, { target: { value: '  corr-99  ' } });
    await waitFor(() =>
      expect(mockApi.provisioning.history).toHaveBeenCalledWith('okta-scim', 'corr-99')
    );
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
    await new Promise((resolve) => setTimeout(resolve, 350));
    expect(mockApi.provisioning.history).not.toHaveBeenCalledWith('entra-scim', 'stale-corr');
  });
});
