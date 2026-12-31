import { fireEvent, screen, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import userEvent from '@testing-library/user-event';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { AppShell } from './AppShell';

describe('AppShell', () => {
  it.each([['templates', 'Email templates'], ['history', 'Delivery history']])('identifies the nested email %s destination', (path, title) => {
    const reveal = vi.spyOn(HTMLElement.prototype, 'scrollIntoView');
    renderManagementWeb(<AppShell />, { auth: makeAuth(), initialEntries: [`/settings/email/${path}`] });
    const current = screen.getByRole('link', { name: 'Email notifications' });
    expect(current).toHaveAttribute('aria-current', 'page');
    expect(reveal.mock.contexts).toContain(current);
    reveal.mockRestore();
    const trail = within(screen.getByRole('navigation', { name: 'Breadcrumbs' }));
    expect(trail.getByText('Email notifications')).toBeInTheDocument();
    expect(trail.getByText(title)).toHaveAttribute('aria-current', 'page');
  });

  it('distinguishes detail pages in the browser title without exposing identifiers', () => {
    renderManagementWeb(<AppShell />, { auth: makeAuth(), initialEntries: ['/users/private-id'] });
    expect(document.title).toBe('Users · Details — OpenIdentityStack Management');
  });

  it('keeps the active section in the breadcrumb even when its link is unavailable', () => {
    renderManagementWeb(<AppShell />, { auth: makeAuth({ permissions: [] }), initialEntries: ['/users'] });
    expect(screen.getByRole('navigation', { name: 'Breadcrumbs' })).toHaveTextContent('Users');
    expect(screen.queryByText('People and access')).not.toBeInTheDocument();
  });

  it('excludes the collapsed mobile drawer from navigation and closes on Escape', async () => {
    const media = window.matchMedia('');
    vi.spyOn(window, 'matchMedia').mockImplementation(query => ({ ...media, matches: query.includes('48em') }));
    const user = userEvent.setup();
    renderManagementWeb(<AppShell />, { auth: makeAuth() });
    const menu = document.getElementById('management-sidebar');
    expect(menu).toHaveAttribute('inert');
    await user.click(screen.getByLabelText('Open navigation'));
    expect(menu).not.toHaveAttribute('inert');
    fireEvent.keyDown(screen.getByLabelText('Close navigation'), { key: 'Escape' });
    expect(menu).toHaveAttribute('inert');
  });

  it('renders the full navigation for an operator with all permissions', () => {
    renderManagementWeb(<AppShell />, { auth: makeAuth(), initialEntries: ['/'] });

    const nav = screen.getByRole('navigation', { name: /management navigation/i });
    expect(screen.getByRole('link', { name: 'Skip to main content' })).toHaveAttribute('href', '#' + screen.getByRole('main').id);
    expect(within(nav).getByRole('link', { name: 'Overview' })).toHaveAttribute('href', '/');
    expect(within(nav).getByRole('link', { name: 'Users' })).toHaveAttribute('href', '/users');
    expect(within(nav).getByRole('link', { name: 'Applications' })).toHaveAttribute('href', '/applications');
    expect(within(nav).getByRole('link', { name: 'Application permissions' })).toHaveAttribute('href', '/application-permissions');
    expect(within(nav).getByRole('link', { name: 'Audit' })).toHaveAttribute('href', '/audit-entries');
    expect(screen.getByRole('button', { name: /operator menu/i })).toBeInTheDocument();
  });

  it('hides navigation items the operator lacks permission for', () => {
    renderManagementWeb(<AppShell />, { auth: makeAuth({ permissions: ['users:read'] }), initialEntries: ['/users'] });

    const nav = screen.getByRole('navigation', { name: /management navigation/i });
    expect(within(nav).getByRole('link', { name: 'Overview' })).toBeInTheDocument();
    expect(within(nav).getByRole('link', { name: 'Users' })).toBeInTheDocument();
    expect(within(nav).queryByRole('link', { name: 'Roles' })).not.toBeInTheDocument();
    expect(within(nav).queryByRole('link', { name: 'Audit' })).not.toBeInTheDocument();
  });

  it('shows the management breadcrumb for the current section', () => {
    renderManagementWeb(<AppShell />, { auth: makeAuth(), initialEntries: ['/applications'] });

    const breadcrumbs = screen.getByRole('navigation', { name: /breadcrumbs/i });
    expect(within(breadcrumbs).getByText('Management')).toBeInTheDocument();
    expect(within(breadcrumbs).getByText('Applications')).toBeInTheDocument();
  });
});
