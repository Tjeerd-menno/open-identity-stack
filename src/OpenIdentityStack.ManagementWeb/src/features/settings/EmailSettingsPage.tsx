import { FieldPlaceholder } from '@/components/Loading';
import { Link } from 'react-router';
import { useState } from 'react';
import { Alert, Badge, Button, Group, Skeleton, PasswordInput, Select, SimpleGrid, Stack, Switch, Text, TextInput } from '@mantine/core';
import { useForm } from '@mantine/form';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { PageHeader, SectionCard } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';

type Settings = Awaited<ReturnType<typeof api.settings.getEmailSettings>>;
const queryKey = ['email-settings'];

export default function EmailSettingsPage() {
  const query = useQuery({ queryKey, queryFn: api.settings.getEmailSettings, refetchOnWindowFocus: false });
  return <Stack gap="lg">
    <PageHeader title="Email notifications"
      actions={<Group gap="sm">
        <Button component={Link} to="/settings/email/templates" variant="default">Email templates</Button>
        <Button component={Link} to="/settings/email/history" variant="default">Delivery history</Button>
      </Group>} />
    {query.isLoading && <Stack gap="lg" aria-busy>
      <Skeleton height={42} width="50%" />
      <SectionCard title="SMTP relay">
        <SimpleGrid cols={{ base: 1, sm: 2 }}>
          {Array.from({ length: 5 }, (_, i) => <FieldPlaceholder key={i} />)}
        </SimpleGrid>
      </SectionCard>
      <SectionCard title="Review recipients"><FieldPlaceholder /></SectionCard>
      <SectionCard title="Email links"><SimpleGrid cols={{ base: 1, sm: 2 }}><FieldPlaceholder /><FieldPlaceholder /></SimpleGrid></SectionCard>
    </Stack>}
    {query.error && <Alert color="red">{getApiErrorMessage(query.error)}</Alert>}
    {query.data && <EmailForm key={query.data.revision} saved={query.data} />}
  </Stack>;
}

function EmailForm({ saved }: { saved: Settings }) {
  const cache = useQueryClient();
  const [recipient, setRecipient] = useState<string | null>(saved.administrators[0] ?? null);
  const [busy, setBusy] = useState<'save' | 'test' | null>(null);
  const [feedback, setFeedback] = useState<{ color: string; message: string }>();
  const form = useForm({
    initialValues: { ...saved, username: saved.username ?? '', password: '' },
    validate: {
      administrators: values => values.length === 0 || values.some(value => !value.trim()) ? 'Add a reviewer email address.' : null,
      password: (value, values) => values.username.trim() && !value &&
        (!saved.hasPassword || values.host !== saved.host || Number(values.port) !== saved.port || values.username !== saved.username)
        ? 'Enter a password for this SMTP account.' : null,
    },
  });
  const dirty = form.isDirty();
  const addresses = form.values.administrators;

  async function save() {
    setBusy('save');
    setFeedback(undefined);
    try {
      const { password, ...values } = form.values;
      const updated = await api.settings.saveEmailSettings({
        ...values, port: Number(values.port), username: values.username.trim() || null,
      }, values.username.trim() && password ? password : undefined);
      cache.setQueryData(queryKey, updated);
    } catch (error) {
      setFeedback({ color: 'red', message: getApiErrorMessage(error) });
    } finally {
      setBusy(null);
    }
  }

  async function test() {
    if (!recipient || dirty) return;
    setBusy('test');
    setFeedback(undefined);
    try {
      await api.settings.sendTestEmail(saved.revision, recipient);
      setFeedback({ color: 'teal', message: `The relay accepted a test email for ${recipient}.` });
    } catch (error) {
      setFeedback({ color: 'red', message: getApiErrorMessage(error) });
    } finally {
      void cache.invalidateQueries({ queryKey: ['mail-history'] });
      setBusy(null);
    }
  }

  return <Stack gap="lg">
    <form onSubmit={form.onSubmit(save)}>
      <fieldset disabled={busy !== null} style={{ border: 0, padding: 0, margin: 0, minWidth: 0 }}>
        <Stack gap="lg">
          <Group justify="space-between">
            <Switch label="Enable email delivery" description="Pausing stops new notifications and holds queued messages."
              {...form.getInputProps('enabled', { type: 'checkbox' })} />
            {!saved.enabled && <Badge color="orange">Delivery paused</Badge>}
          </Group>
          <SectionCard title="SMTP relay" description="STARTTLS is required. Leave the username blank for a relay without authentication.">
            <SimpleGrid cols={{ base: 1, sm: 2 }}>
              <TextInput label="SMTP host" required placeholder="smtp.example.org" {...form.getInputProps('host')} />
              <TextInput label="Port" type="number" min={1} max={65535} required {...form.getInputProps('port')} />
              <TextInput label="Username" autoComplete="off" {...form.getInputProps('username')} />
              <PasswordInput label="SMTP password" autoComplete="new-password" disabled={!form.values.username.trim()}
                placeholder={saved.hasPassword ? 'Leave blank to keep saved password' : 'Enter password'}
                {...form.getInputProps('password')} />
              <TextInput label="Sender email" type="email" required {...form.getInputProps('from')} />
            </SimpleGrid>
            {saved.hasPassword && !form.values.username.trim() &&
              <Alert mt="sm" color="orange">Saving without a username will remove the saved credentials.</Alert>}
          </SectionCard>
          <SectionCard title="Review recipients" description="New requests alert these mailboxes. Decisions go directly to the requester.">
            <Stack gap="sm">
              {addresses.map((_, index) => <Group key={index} align="end">
                <TextInput flex={1} required type="email" label={`Recipient ${index + 1}`}
                  {...form.getInputProps(`administrators.${index}`)} />
                <Button variant="subtle" color="red" aria-label={`Remove recipient ${index + 1}`}
                  onClick={() => form.removeListItem('administrators', index)}>Remove</Button>
              </Group>)}
              {form.errors.administrators && <Text c="red" size="sm">{form.errors.administrators}</Text>}
              <Button variant="default" w="fit-content" disabled={addresses.length >= 100}
                onClick={() => form.insertListItem('administrators', '')}>Add recipient</Button>
            </Stack>
          </SectionCard>
          <SectionCard title="Email links" description="Use full HTTPS addresses without query strings or fragments.">
            <SimpleGrid cols={{ base: 1, sm: 2 }}>
              <TextInput label="Administrator review URL" type="url" required placeholder="https://admin.example.org/access-requests"
                {...form.getInputProps('reviewUrl')} />
              <TextInput label="My requests URL" type="url" required placeholder="https://login.example.org/Account/AccessRequests"
                {...form.getInputProps('accountUrl')} />
            </SimpleGrid>
          </SectionCard>
          <Group justify="flex-end">
            <Text size="sm" c="dimmed">{dirty ? 'Unsaved changes' : saved.revision === '00000000-0000-0000-0000-000000000000' ? 'Deployment defaults' : 'Settings saved'}</Text>
            <Button variant="default" disabled={!dirty} onClick={() => form.reset()}>Discard changes</Button>
            <Button type="submit" disabled={!dirty} loading={busy === 'save'}>Save settings</Button>
          </Group>
        </Stack>
      </fieldset>
    </form>
    {feedback && <Alert color={feedback.color} role="status">{feedback.message}</Alert>}
    <SectionCard title="Test email" description={dirty ? 'Save or discard changes before testing.' : 'Send one test using saved settings, even when delivery is paused.'}>
      <Group align="end">
        <Select label="Test recipient" flex={1} value={recipient} onChange={setRecipient}
          data={[...new Set(saved.administrators)]} disabled={dirty || !!busy} allowDeselect={false} />
        <Button variant="light" onClick={test} loading={busy === 'test'} disabled={dirty || !!busy || !recipient}>Send test email</Button>
      </Group>
    </SectionCard>
  </Stack>;
}
