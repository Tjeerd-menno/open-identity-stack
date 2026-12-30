import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { mockApi, resetApiMocks } from '@/test/mock-api';
import { makeAuth, renderManagementWeb } from '@/test/render';
import MailTemplatesPage from './MailTemplatesPage';

vi.mock('@/lib/api', async () => (await import('@/test/mock-api')).apiWithErrorMessage);

const templates = [
  {
    draft: { kind: 'submitted' as const, revision: 'r1', subject: 'New {{request_id}}', body: 'Body {{review_url}}' },
    defaults: { subject: 'New {{request_id}}', body: 'Body {{review_url}}' },
    fields: ['request_id', 'review_url'],
  },
  {
    draft: { kind: 'approved' as const, revision: 'r1', subject: 'Approved {{request_id}}', body: 'Approved body' },
    defaults: { subject: 'Approved {{request_id}}', body: 'Approved body' },
    fields: ['request_id'],
  },
];

describe('MailTemplatesPage', () => {
  beforeEach(() => {
    resetApiMocks();
    mockApi.settings.getMailTemplates.mockResolvedValue(templates);
    mockApi.settings.getEmailSettings.mockResolvedValue({
      revision: 'settings-1',
      enabled: true,
      host: 'smtp.example.org',
      port: 587,
      username: null,
      from: 'noreply@example.org',
      administrators: ['admin@example.org'],
      reviewUrl: 'https://admin.example.org/access-requests',
      accountUrl: 'https://login.example.org/Account/AccessRequests',
      hasPassword: false,
    });
    mockApi.settings.previewMailTemplate.mockImplementation(async (draft: { kind: string; subject: string; body: string }) => ({
      subject: `Rendered(${draft.kind}): ${draft.subject}`,
      body: draft.body,
    }));
  });

  it('moves focus between the editor and preview without publishing', async () => {
    renderManagementWeb(<MailTemplatesPage />, { auth: makeAuth() });
    const jump = await screen.findByRole('button', { name: 'Go to preview and test' });
    fireEvent.click(jump);
    expect(screen.getByRole('region', { name: 'Preview and test' })).toHaveFocus();
    expect(screen.getByRole('heading', { level: 2, name: 'Sample preview' })).toBeVisible();
    fireEvent.click(screen.getByRole('button', { name: 'Back to editor' }));
    expect(jump).toHaveFocus();
    expect(mockApi.settings.saveMailTemplate).not.toHaveBeenCalled();
  });

  it('requires confirmation before replacing an edited template with defaults', async () => {
    const user = userEvent.setup();
    renderManagementWeb(<MailTemplatesPage />, { auth: makeAuth() });
    const subject = await screen.findByLabelText('Subject');
    fireEvent.change(subject, { target: { value: 'Keep my draft' } });
    const restore = screen.getByRole('button', { name: 'Restore default' });
    await user.click(restore);
    await user.click(await screen.findByRole('button', { name: 'Cancel' }));
    expect(subject).toHaveValue('Keep my draft');
    await user.click(restore);
    await user.click(await screen.findByRole('button', { name: 'Replace draft' }));
    expect(subject).toHaveValue(templates[0].defaults.subject);
    expect(mockApi.settings.saveMailTemplate).not.toHaveBeenCalled();
  });

  it('identifies failed services and retries only the selected request', async () => {
    const user = userEvent.setup();
    mockApi.settings.getMailTemplates.mockRejectedValueOnce(new Error('Unavailable'));
    mockApi.settings.getEmailSettings.mockRejectedValueOnce(new Error('Unavailable'));
    renderManagementWeb(<MailTemplatesPage />, { auth: makeAuth() });
    const title = await screen.findByText('Could not load email templates');
    expect(await screen.findByText('Could not load email settings')).toBeVisible();
    await user.click(within(title.closest<HTMLElement>('[role="alert"]')!).getByRole('button', { name: 'Retry' }));
    expect(await screen.findByLabelText('Subject')).toBeVisible();
    expect(mockApi.settings.getEmailSettings).toHaveBeenCalledTimes(1);
    await user.click(screen.getByRole('button', { name: 'Retry' }));
    expect(await screen.findByText('Send to admin@example.org')).toBeInTheDocument();
  });

  it('inserts a field at the subject caret using the keyboard without changing the body', async () => {
    const user = userEvent.setup();
    renderManagementWeb(<MailTemplatesPage />, { auth: makeAuth() });
    const subject = await screen.findByLabelText<HTMLInputElement>('Subject');
    subject.focus();
    subject.setSelectionRange(4, 4);
    await user.tab();
    expect(screen.getByRole('button', { name: 'Insert field into subject' })).toHaveFocus();
    await user.keyboard('{Enter}');
    const item = await screen.findByRole('menuitem', { name: '{{request_id}}' });
    await user.keyboard('{ArrowDown}');
    await waitFor(() => expect(item).toHaveFocus());
    await user.keyboard('{Enter}');
    expect(subject).toHaveValue('New {{request_id}}{{request_id}}');
    expect(screen.getByLabelText('Message body')).toHaveValue('Body {{review_url}}');
  });

  it('previews immediately on tab open and skips redundant requests when switching back to an unchanged tab', async () => {
    renderManagementWeb(<MailTemplatesPage />, { auth: makeAuth() });

    expect(await screen.findByText('Rendered(submitted): New {{request_id}}')).toBeInTheDocument();
    expect(mockApi.settings.previewMailTemplate).toHaveBeenCalledTimes(1);

    fireEvent.click(screen.getByRole('tab', { name: 'Approved' }));
    expect(await screen.findByText('Rendered(approved): Approved {{request_id}}')).toBeInTheDocument();
    expect(mockApi.settings.previewMailTemplate).toHaveBeenCalledTimes(2);

    fireEvent.click(screen.getByRole('tab', { name: 'New request' }));
    expect(screen.getByText('Rendered(submitted): New {{request_id}}')).toBeInTheDocument();
    await act(async () => { await new Promise((resolve) => setTimeout(resolve, 350)); });
    expect(mockApi.settings.previewMailTemplate).toHaveBeenCalledTimes(2);
  });

  it('debounces preview requests while editing a template draft', async () => {
    renderManagementWeb(<MailTemplatesPage />, { auth: makeAuth() });
    expect(await screen.findByText('Rendered(submitted): New {{request_id}}')).toBeInTheDocument();

    // Only the active tab's editor is mounted in the DOM (keepMounted={false}).
    expect(screen.getAllByLabelText('Subject')).toHaveLength(1);
    const subjectInput = screen.getByLabelText('Subject');
    fireEvent.change(subjectInput, { target: { value: 'Updated subject' } });
    expect(mockApi.settings.previewMailTemplate).toHaveBeenCalledTimes(1);

    await waitFor(() => expect(screen.getByText('Rendered(submitted): Updated subject')).toBeInTheDocument());
    expect(mockApi.settings.previewMailTemplate).toHaveBeenCalledTimes(2);

    // Switching tabs unmounts the inactive editor while preserving unsaved draft edits.
    fireEvent.click(screen.getByRole('tab', { name: 'Approved' }));
    expect(await screen.findByText('Rendered(approved): Approved {{request_id}}')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('tab', { name: 'New request · Unsaved' }));
    expect(screen.getByLabelText('Subject')).toHaveValue('Updated subject');
    expect(screen.getByText('Rendered(submitted): Updated subject')).toBeInTheDocument();
  });

  it('preserves pending save state across tab switches until the save completes', async () => {
    let resolveSave!: (saved: {
      draft: { kind: 'submitted'; revision: string; subject: string; body: string };
      defaults: { subject: string; body: string };
      fields: string[];
    }) => void;
    mockApi.settings.saveMailTemplate.mockReturnValue(
      new Promise((resolve) => {
        resolveSave = resolve;
      })
    );

    renderManagementWeb(<MailTemplatesPage />, { auth: makeAuth() });
    expect(await screen.findByText('Rendered(submitted): New {{request_id}}')).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText('Subject'), { target: { value: 'In-flight subject' } });
    await waitFor(() => expect(screen.getByText('Rendered(submitted): In-flight subject')).toBeInTheDocument());

    fireEvent.click(screen.getByRole('button', { name: 'Save template' }));
    expect(screen.getByLabelText('Subject')).toBeDisabled();

    // Switch away and back while save is still pending: inputs must stay disabled.
    fireEvent.click(screen.getByRole('tab', { name: 'Approved' }));
    expect(await screen.findByText('Rendered(approved): Approved {{request_id}}')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('tab', { name: 'New request · Unsaved' }));
    expect(screen.getByLabelText('Subject')).toBeDisabled();

    resolveSave({
      defaults: templates[0].defaults,
      fields: templates[0].fields,
      draft: { kind: 'submitted', revision: 'r2', subject: 'In-flight subject', body: templates[0].draft.body },
    });
    await waitFor(() => expect(screen.getByLabelText('Subject')).not.toBeDisabled());
    expect(screen.getByText(/Template saved/)).toBeInTheDocument();
  });
});
