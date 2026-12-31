import {
  ActionIcon,
  AppShell as MantineAppShell,
  Avatar,
  Box,
  Burger,
  CloseButton,
  Group,
  Menu,
  NavLink,
  Stack,
  Text,
  ThemeIcon,
  Tooltip,
  UnstyledButton,
} from '@mantine/core';
import { useDisclosure, useElementSize, useFocusTrap, useMediaQuery } from '@mantine/hooks';
import { Fragment, useEffect, useLayoutEffect, useMemo, useRef } from 'react';
import { Link, Outlet, useLocation } from 'react-router';
import { useAuth } from '@/lib/auth-context';
import { NAV, visibleNavigation, type NavItem } from '@/lib/navigation';
import { getInitials } from '@/lib/format';
import { useThemePreference } from './ThemeProvider';
import { Icon } from './Icon';

function isActive(pathname: string, item: NavItem): boolean {
  if (pathname.startsWith('/providers/settings') && item.to === '/providers') {
    return false;
  }
  if (item.to === '/') {
    return pathname === '/';
  }
  return pathname === item.to || pathname.startsWith(`${item.to}/`);
}

const HEADER_HEIGHT = 61;

export function AppShell() {
  const [opened, { close, open }] = useDisclosure();
  // The header and rail scale with root text size. Media queries alone miss text-only zoom.
  const { ref: header, height } = useElementSize();
  const breakpoint = `${Math.max(48, 48 * height / HEADER_HEIGHT)}em`;
  const mobile = useMediaQuery(`(width < ${breakpoint})`);
  const trigger = useRef<HTMLButtonElement>(null);
  const activeLink = useRef<HTMLAnchorElement>(null);
  const trap = useFocusTrap(!!mobile && opened);
  function dismiss() {
    close();
    requestAnimationFrame(() => trigger.current?.focus());
  }
  const auth = useAuth();
  const { resolvedTheme, toggle: toggleTheme } = useThemePreference();
  const location = useLocation();

  const visibleNav = useMemo(() => visibleNavigation(auth.permissions), [auth.permissions]);

  const current = Object.values(NAV).flat().find(item => isActive(location.pathname, item));
  useEffect(() => {
    if (!mobile || opened) activeLink.current?.scrollIntoView({ block: 'nearest' });
  }, [current, location.pathname, mobile, opened]);

  const operatorInitials = useMemo(() => getInitials(auth.displayName), [auth.displayName]);

  return (
    <MantineAppShell
      layout="alt"
      header={{ height: HEADER_HEIGHT }}
      navbar={{ width: 264, breakpoint, collapsed: { mobile: !opened } }}
      padding={0}
    >
      <MantineAppShell.Header ref={header} inert={mobile && opened}>
        <a className="mw-skip" href="#management-content">Skip to main content</a>
        <Group h="100%" px="lg" gap="sm" wrap="nowrap">
          <Burger
            aria-expanded={opened}
            ref={trigger}
            aria-controls="management-sidebar"
            aria-label="Open navigation"
            w={44} h={44} ml={-8} style={{ flexShrink: 0 }}
            display={mobile ? undefined : 'none'}
            onClick={open}
            opened={opened}
            size="sm"
          />
          <Breadcrumbs current={current} pathname={location.pathname} mobile={mobile} />
        </Group>
      </MantineAppShell.Header>

      <MantineAppShell.Navbar
        id="management-sidebar" ref={trap} inert={mobile && !opened}
        onKeyDown={event => {
          if (mobile && event.key === 'Escape' && !event.defaultPrevented) dismiss();
        }}>
        <MantineAppShell.Section className="mw-nav-header">
          <Group h={HEADER_HEIGHT} px="lg" gap="xs" wrap="nowrap" style={{ borderBottom: '1px solid var(--mw-border)' }}>
            <ThemeIcon color="blue" radius="md" size={30} variant="filled">
              <Icon name="shield-check" size={18} stroke={2.2} />
            </ThemeIcon>
            <Text fw={700} size="md" style={{ letterSpacing: '-0.2px' }}>
              OpenIdentity
              <Text c="blue" component="span" fw={700} inherit>
                Stack
              </Text>
            </Text>
            <CloseButton display={mobile ? undefined : 'none'} ml="auto" size={44} data-autofocus aria-label="Close navigation" onClick={dismiss} />
          </Group>
        </MantineAppShell.Section>

        <MantineAppShell.Section grow px="sm" py={4} className="mw-nav-scroll">
          <nav aria-label="Management navigation">
            <Stack gap={0}>
              {visibleNav.map(({ section, links }) => (
                <Fragment key={section}>
                  {section && <Text size="xs" fw={600} c="dimmed" px="sm" mt={4}>{section}</Text>}
                  {links.map(item => (
                    <NavLink
                      key={item.to}
                      ref={current === item ? activeLink : undefined}
                      active={current === item}
                      component={Link}
                      label={item.label}
                      leftSection={<Icon name={item.icon} size={18} />}
                      aria-current={current === item ? 'page' : undefined}
                      onClick={mobile && location.pathname === item.to ? dismiss : close}
                      to={item.to}
                      py={5}
                      mih={mobile ? 44 : 36}
                    />
                  ))}
                </Fragment>
              ))}
            </Stack>
          </nav>
        </MantineAppShell.Section>

        <MantineAppShell.Section p="sm" style={{ borderTop: '1px solid var(--mw-border)' }}>
          <Group gap="xs" justify="space-between" mb="xs">
            <Text c="dimmed" size="xs">
              Appearance
            </Text>
            <Tooltip label={resolvedTheme === 'dark' ? 'Light appearance' : 'Dark appearance'} withArrow>
              <ActionIcon aria-label="Toggle appearance" size={mobile ? 44 : 28} onClick={toggleTheme} variant="subtle" color="gray">
                <Icon name={resolvedTheme === 'dark' ? 'sun' : 'moon'} size={18} />
              </ActionIcon>
            </Tooltip>
          </Group>
          <Menu position="top-end" shadow="md" width={200}>
            <Menu.Target>
              <UnstyledButton
                aria-label="Operator menu"
                style={{
                  display: 'flex',
                  alignItems: 'center',
                  gap: 10,
                  width: '100%',
                  padding: '8px 10px',
                  borderRadius: 'var(--mantine-radius-md)',
                  background: 'var(--mw-surface-sunken)',
                }}
              >
                <Avatar color="blue" name={auth.displayName} size={34}>
                  {operatorInitials}
                </Avatar>
                <Box style={{ minWidth: 0, flex: 1 }}>
                  <Text fw={600} size="sm" truncate>
                    {auth.displayName}
                  </Text>
                  <Text c="dimmed" size="xs" truncate>
                    Operator
                  </Text>
                </Box>
                <Icon name="chevron-up" size={16} color="var(--mw-text-muted)" />
              </UnstyledButton>
            </Menu.Target>
            <Menu.Dropdown>
              <Menu.Label>{auth.displayName}</Menu.Label>
              <Menu.Item leftSection={<Icon name="log-out" size={16} />} onClick={() => void auth.logout()}>
                Sign out
              </Menu.Item>
            </Menu.Dropdown>
          </Menu>
        </MantineAppShell.Section>
      </MantineAppShell.Navbar>

      <MantineAppShell.Main id="management-content" tabIndex={-1} inert={mobile && opened} style={{ background: 'var(--mw-surface-sunken)' }}>
        <Box mx="auto" p={{ base: 16, sm: 28 }} style={{ maxWidth: 1080 }}>
          <Outlet />
        </Box>
      </MantineAppShell.Main>
    </MantineAppShell>
  );
}

function Breadcrumbs({ current, pathname, mobile }: { current?: NavItem; pathname: string; mobile?: boolean }) {
  const section = current?.label ?? 'Overview';
  const nested = pathname === '/settings/email/templates' ? 'Email templates'
    : pathname === '/settings/email/history' ? 'Delivery history' : null;
  useLayoutEffect(() => {
    const title = nested ?? (current && pathname !== current.to ? `${section} · Details` : section);
    document.title = `${title} — OpenIdentityStack Management`;
  }, [current, pathname, nested, section]);
  return (
    <nav aria-label="Breadcrumbs">
      <Group gap={8} wrap="nowrap">
        <Group display={mobile ? 'none' : undefined} gap={8} wrap="nowrap">
          <Text c="dimmed" size="sm">Management</Text>
          <Icon name="chevron-right" size={14} color="var(--mw-text-muted)" />
          {nested && <>
            <Text c="dimmed" size="sm">{section}</Text>
            <Icon name="chevron-right" size={14} color="var(--mw-text-muted)" />
          </>}
        </Group>
        <Text fw={600} size="sm" aria-current="page">{nested ?? section}</Text>
      </Group>
    </nav>
  );
}
