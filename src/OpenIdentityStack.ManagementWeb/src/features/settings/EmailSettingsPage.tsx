import { FieldPlaceholder } from '@/components/Loading';
import { Link } from 'react-router';
import { useEffect, useRef, useState } from 'react';
import { Alert, Badge, Button, Group, Skeleton, PasswordInput, SimpleGrid, Stack, Switch, Text, TextInput } from '@mantine/core';
import { useForm } from '@mantine/form';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ErrorState, PageHeader, SectionCard } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { UnsavedChanges } from '@/components/UnsavedChanges';
import { useAddedInput } from '@/lib/use-added-input';
import { TestEmailControls } from './TestEmailControls';

type Settings = Awaited<ReturnType<typeof api.settings.getEmailSettings>>;
const queryKey = ['email-settings'];

export default function EmailSettingsPage() {
  const query = useQuery({ queryKey, queryFn: api.settings.getEmailSettings, refetchOnWindowFocus: false });
  const [savedRevision, setSavedRevision] = useState<string>();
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
    {query.error && <ErrorState title="Could not load email settings" message={getApiErrorMessage(query.error)}
      onRetry={() => void query.refetch()} />}
    {query.data && <EmailForm key={query.data.revision} saved={query.data}
      confirmed={!!savedRevision && savedRevision === query.data.revision} onSaved={setSavedRevision} />}
  </Stack>;
}

function EmailForm({ saved, confirmed, onSaved }: { saved: Settings; confirmed: boolean; onSaved: (revision?: string) => void }) {
  const cache = useQueryClient();
  const receipt = useRef<HTMLDivElement>(null);
  useEffect(() => { if (confirmed) receipt.current?.focus(); }, [confirmed]);
  const [recipient, setRecipient] = useState<string | null>(saved.administrators[0] ?? null);
  const [busy, setBusy] = useState<'save' | 'test' | null>(null);
  const [feedback, setFeedback] = useState<{ color: string; message: string }>();
  const form = useEmailForm(saved, confirmed, onSaved);
  const dirty = form.isDirty();

  async function save() {
    setBusy('save');
    setFeedback(undefined);
    try {
      const { password, ...values } = form.values;
      const updated = await api.settings.saveEmailSettings({
        ...values, administrators: values.administrators.map(row => row.address),
        port: Number(values.port), username: values.username.trim() || null,
      }, values.username.trim() && password ? password : undefined);
      cache.setQueryData(queryKey, updated);
      onSaved(updated.revision);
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
    {confirmed && !dirty && <Alert color="teal" role="status" ref={receipt} tabIndex={-1}>
      Settings saved. Email delivery is {saved.enabled ? 'on' : 'paused'}.
    </Alert>}
    {dirty && <UnsavedChanges subject="email" />}
    <form onSubmit={form.onSubmit(save)}>
      <fieldset disabled={busy !== null} style={{ border: 0, padding: 0, margin: 0, minWidth: 0 }}>
        <Stack gap="lg">
          <DeliveryControl form={form} enabled={saved.enabled} saving={busy === 'save'} />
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
          <ReviewRecipients form={form} />
          <SectionCard title="Email links" description="Use full HTTPS addresses. Remove any query strings and fragments.">
            <SimpleGrid cols={{ base: 1, sm: 2 }}>
              <TextInput label="Administrator review URL" type="url" required placeholder="https://admin.example.org/access-requests"
                {...form.getInputProps('reviewUrl')} />
              <TextInput label="My requests URL" type="url" required placeholder="https://login.example.org/Account/AccessRequests"
                {...form.getInputProps('accountUrl')} />
            </SimpleGrid>
          </SectionCard>
          <SaveSettings form={form} saved={saved} saving={busy === 'save'} />
        </Stack>
      </fieldset>
    </form>
    {feedback && <Alert color={feedback.color} role="status">{feedback.message}</Alert>}
    <SectionCard title="Test email" description={dirty ? 'Save or discard changes before testing.' : 'Send one test using saved settings, even when delivery is paused.'}>
      <TestEmailControls address={recipient} onChange={setRecipient} recipients={[...new Set(saved.administrators)]}
        onSend={test} sending={busy === 'test'} disabled={dirty || !!busy} />
    </SectionCard>
  </Stack>;
}

function useEmailForm(saved: Settings, confirmed: boolean, onSaved: (revision?: string) => void) {
  return useForm({
    initialValues: { ...saved, username: saved.username ?? '', password: '',
      administrators: saved.administrators.map((address, id) => ({ id, address })),
    },
    onValuesChange: () => { if (confirmed) onSaved(); },
    validate: {
      administrators: values => values.length === 0 || values.some(row => !row.address.trim()) ? 'Add a reviewer email address.' : null,
      password: (value, values) => values.username.trim() && !value &&
        (!saved.hasPassword || values.host !== saved.host || Number(values.port) !== saved.port || values.username !== saved.username)
        ? 'Enter a password for this SMTP account.' : null,
    },
  });
}

type EmailFormState = ReturnType<typeof useEmailForm>;

function ReviewRecipients({ form }: { form: EmailFormState }) {
  const addresses = form.values.administrators;
  const input = useAddedInput(addresses.length);
  const nextId = useRef(addresses.length);
  return <SectionCard title="Review recipients" description="New requests alert these mailboxes. Decisions go directly to the requester.">
    <Stack gap="sm">
      {addresses.map((row, index) => <Group key={row.id} align="end">
        <TextInput flex={1} required type="email" label={`Recipient ${index + 1}`}
          ref={index === addresses.length - 1 ? input.last : undefined}
          {...form.getInputProps(`administrators.${index}.address`)} />
        <Button variant="subtle" color="red" aria-label={`Remove recipient ${index + 1}`}
          onClick={() => form.removeListItem('administrators', index)}>Remove</Button>
      </Group>)}
      {form.errors.administrators && <Text c="red" size="sm">{form.errors.administrators}</Text>}
      <Button type="button" variant="default" mih={44} w="fit-content" disabled={addresses.length >= 100}
        onClick={() => input.add(() => form.insertListItem('administrators', { id: nextId.current++, address: '' }))}>Add recipient</Button>
    </Stack>
  </SectionCard>;
}

function DeliveryControl({ form, enabled, saving }: { form: EmailFormState; enabled: boolean; saving: boolean }) {
  const changingDelivery = enabled !== form.values.enabled;
  const alsoSaving = changingDelivery ? [
    ['host', 'port', 'username', 'password', 'from'].some(field => form.isDirty(field)) && 'SMTP relay',
    form.isDirty('administrators') && 'Review recipients',
    (form.isDirty('reviewUrl') || form.isDirty('accountUrl')) && 'Email links',
  ].filter(Boolean) : [];
  return <>
    <Group justify="space-between">
      <Switch label="Enable email delivery" description="Pausing stops new email and holds the queue."
        styles={{ description: { lineHeight: 1.4, textWrap: 'pretty' } }}
        {...form.getInputProps('enabled', { type: 'checkbox' })} />
      {!enabled && !changingDelivery && <Badge color="orange">Delivery paused</Badge>}
    </Group>
    {changingDelivery && <Group role="status" justify="space-between">
      <Stack gap={4} id="delivery-changes">
        <Text size="sm" fw={600}>{enabled
          ? 'Delivery is still on. Save settings to pause it.'
          : 'Delivery is still paused. Save settings to resume it.'}</Text>
        {!!alsoSaving.length && <Text size="sm">Also saving · {alsoSaving.join(' · ')}</Text>}
      </Stack>
      <Button type="submit" aria-describedby="delivery-changes" loading={saving} mih={44}
        h="auto" py="xs" maw="100%" styles={{ label: { whiteSpace: 'normal', lineHeight: 1.4 } }}>
        {alsoSaving.length ? 'Save all changes' : 'Save'} and {enabled ? 'pause' : 'resume'} delivery
      </Button>
    </Group>}
  </>;
}

function SaveSettings({ form, saved, saving }: { form: EmailFormState; saved: Settings; saving: boolean }) {
  const dirty = form.isDirty();
  const changingDelivery = saved.enabled !== form.values.enabled;
  return <Group justify="flex-end">
    <Text size="sm" c="dimmed">{changingDelivery ? (saved.enabled ? 'Saving will pause delivery.' : 'Saving will resume delivery.')
      : dirty ? 'Unsaved changes' : saved.revision === '00000000-0000-0000-0000-000000000000' ? 'Deployment defaults' : 'No unsaved changes'}</Text>
    <Button variant="default" disabled={!dirty} onClick={() => form.reset()}>Discard changes</Button>
    <Button type="submit" aria-describedby={changingDelivery ? 'delivery-changes' : undefined}
      disabled={!dirty} loading={saving}>Save settings</Button>
  </Group>;
}
