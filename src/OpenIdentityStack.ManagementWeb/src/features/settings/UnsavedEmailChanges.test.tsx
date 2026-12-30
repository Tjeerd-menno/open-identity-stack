import { fireEvent, screen } from '@testing-library/react';
import { Route, Routes } from 'react-router';
import { beforeEach, expect, it, vi } from 'vitest';
import { mockApi, resetApiMocks } from '@/test/mock-api';
import { renderManagementWeb } from '@/test/render';
import EmailSettingsPage from './EmailSettingsPage';
import MailTemplatesPage from './MailTemplatesPage';

vi.mock('@/lib/api', async () => (await import('@/test/mock-api')).apiWithErrorMessage);

beforeEach(() => {
  resetApiMocks();
  mockApi.settings.getEmailSettings.mockResolvedValue({
    revision: 'v1', enabled: true, host: 'smtp.example.org', port: 587, administrators: [], hasPassword: false,
    username: null, from: 'noreply@example.org', reviewUrl: 'https://example.org/review', accountUrl: 'https://example.org',
  });
});

it('shows actual delivery state and protects pending changes until explicitly discarded', async () => {
  renderManagementWeb(<Routes>
    <Route path="/" element={<EmailSettingsPage />} />
    <Route path="/settings/email/history" element={<p>Mail log</p>} />
  </Routes>);
  const toggle = await screen.findByRole('switch', { name: /Enable email delivery/ });
  fireEvent.click(toggle);
  expect(screen.getByText(/Delivery is still on/)).toBeVisible();
  expect(screen.getByRole('button', { name: 'Save and pause delivery' })).toBeEnabled();
  expect(screen.getByRole('button', { name: 'Save settings' })).toBeEnabled();
  const link = screen.getByRole('link', { name: 'Delivery history' });
  fireEvent.click(link);
  fireEvent.click(await screen.findByRole('button', { name: 'Cancel' }));
  expect(toggle).not.toBeChecked();
  fireEvent.click(link);
  fireEvent.click(await screen.findByRole('button', { name: 'Discard and leave' }));
  expect(await screen.findByText('Mail log')).toBeVisible();
  expect(mockApi.settings.saveEmailSettings).not.toHaveBeenCalled();
});

it('summarizes all changes before pausing and announces the saved delivery state', async () => {
  const saved = { revision: 'v2', enabled: false, host: 'new.example.org', port: 587, administrators: ['review@example.org'],
    hasPassword: false, username: null, from: 'noreply@example.org', reviewUrl: 'https://new.example.org/review', accountUrl: 'https://example.org' };
  mockApi.settings.saveEmailSettings.mockResolvedValue(saved);
  renderManagementWeb(<EmailSettingsPage />);
  expect(await screen.findByText('No unsaved changes')).toBeVisible();
  fireEvent.change(screen.getByLabelText(/SMTP host/), { target: { value: saved.host } });
  fireEvent.change(screen.getByLabelText(/Administrator review URL/), { target: { value: saved.reviewUrl } });
  fireEvent.click(screen.getByRole('button', { name: 'Add recipient' }));
  fireEvent.change(screen.getByLabelText(/Recipient 1/), { target: { value: saved.administrators[0] } });
  fireEvent.click(screen.getByRole('switch', { name: /Enable email delivery/ }));
  const save = screen.getByRole('button', { name: 'Save all changes and pause delivery' });
  expect(save).toHaveAccessibleDescription(/SMTP relay · Review recipients · Email links/);
  fireEvent.click(save);
  expect((await screen.findByText('Settings saved. Email delivery is paused.')).closest('[role="status"]')).toHaveFocus();
  expect(mockApi.settings.saveEmailSettings).toHaveBeenCalledWith({ ...saved, revision: 'v1' }, undefined);
});

it('keeps the edited recipient when removing an earlier row', async () => {
  renderManagementWeb(<EmailSettingsPage />);
  const add = await screen.findByRole('button', { name: 'Add recipient' });
  fireEvent.click(add);
  fireEvent.click(add);
  const second = screen.getByLabelText(/Recipient 2/);
  fireEvent.change(second, { target: { value: 'review@example.org' } });
  fireEvent.click(screen.getByRole('button', { name: 'Remove recipient 1' }));
  expect(screen.getByLabelText(/Recipient 1/)).toBe(second);
  expect(second).toHaveValue('review@example.org');
});

it('guards a template draft even when another tab is selected', async () => {
  mockApi.settings.getMailTemplates.mockResolvedValue(['submitted', 'approved'].map(kind => ({
    draft: { kind, revision: 'v1', subject: kind, body: 'Example' }, defaults: { subject: kind, body: 'Example' }, fields: [],
  })));
  mockApi.settings.previewMailTemplate.mockResolvedValue({ subject: 'Preview', body: 'Example' });
  renderManagementWeb(<MailTemplatesPage />);
  fireEvent.change(await screen.findByLabelText('Subject'), { target: { value: 'Draft' } });
  fireEvent.click(screen.getByRole('tab', { name: 'Approved' }));
  fireEvent.click(screen.getByRole('link', { name: 'Delivery history' }));
  fireEvent.click(await screen.findByRole('button', { name: 'Cancel' }));
  fireEvent.click(screen.getByRole('tab', { name: 'New request · Unsaved' }));
  expect(screen.getByLabelText('Subject')).toHaveValue('Draft');
  fireEvent.click(screen.getByRole('button', { name: 'Discard edits' }));
  expect(screen.getByRole('tab', { name: 'New request' })).toBeVisible();
});
