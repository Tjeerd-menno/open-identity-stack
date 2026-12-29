import { FieldPlaceholder } from '@/components/Loading';
import { useEffect, useRef, useState } from 'react';
import { Alert, Badge, Button, Divider, Group, Skeleton, Select, SimpleGrid, Stack, Tabs, Text, Textarea, TextInput } from '@mantine/core';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from 'react-router';
import { PageHeader, SectionCard } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { TemplateHistory } from './TemplateHistory';

type Template = Awaited<ReturnType<typeof api.settings.getMailTemplates>>[number];
type Draft = Template['draft'];
type Settings = Awaited<ReturnType<typeof api.settings.getEmailSettings>>;
type Preview = { draft: Draft; content?: Template['defaults']; error?: string };
const labels = { submitted: 'New request', approved: 'Approved', denied: 'Denied' };
const queryKey = ['mail-templates'];

export default function MailTemplatesPage() {
  const templates = useQuery({ queryKey, queryFn: api.settings.getMailTemplates, refetchOnWindowFocus: false });
  const settings = useQuery({ queryKey: ['email-settings'], queryFn: api.settings.getEmailSettings });
  const [active, setActive] = useState('submitted');

  return <Stack gap="lg">
    <PageHeader title="Email templates"
      actions={<Group gap="sm">
        <Button component={Link} to="/settings/email" variant="default">Email settings</Button>
        <Button component={Link} to="/settings/email/history" variant="default">Delivery history</Button>
      </Group>} />
    {templates.isLoading && <Stack aria-busy>
      <Group>{Object.keys(labels).map(kind => <Skeleton key={kind} height={36} width={110} />)}</Group>
      <Skeleton height={36} width={130} ml="auto" />
      <SimpleGrid cols={{ base: 1, lg: 2 }} spacing="lg">
        <SectionCard title={labels.submitted}><Stack><FieldPlaceholder /><FieldPlaceholder height={210} /></Stack></SectionCard>
        <Stack>
          <SectionCard title="Sample preview"><PreviewPlaceholder /></SectionCard>
          <SectionCard title="Test this draft"><FieldPlaceholder /></SectionCard>
        </Stack>
      </SimpleGrid>
    </Stack>}
    {templates.error && <Alert color="red">{getApiErrorMessage(templates.error)}</Alert>}
    {settings.error && <Alert color="red">{getApiErrorMessage(settings.error)}</Alert>}
    {templates.data && <Tabs value={active} onChange={value => value && setActive(value)}>
      <Tabs.List mb="lg">
        {templates.data.map(({ draft }) => <Tabs.Tab key={draft.kind} value={draft.kind}>{labels[draft.kind]}</Tabs.Tab>)}
      </Tabs.List>
      {templates.data.map(template =>
        <Tabs.Panel key={template.draft.kind} value={template.draft.kind}>
          <Editor active={active === template.draft.kind} template={template} settings={settings.data} />
        </Tabs.Panel>)}
    </Tabs>}
  </Stack>;
}

function Editor({ active, template, settings }: { active: boolean; template: Template; settings?: Settings }) {
  const cache = useQueryClient();
  const [draft, setDraft] = useState(template.draft);
  const [historyOpen, setHistoryOpen] = useState(false);
  const [preview, setPreview] = useState<Preview>();
  const [recipient, setRecipient] = useState<string | null>(null);
  const [busy, setBusy] = useState<'test' | 'save'>();
  const [feedback, setFeedback] = useState<{ color: string; message: string }>();
  const subject = useRef<HTMLInputElement>(null);
  const body = useRef<HTMLTextAreaElement>(null);
  const target = useRef<'subject' | 'body'>('body');
  const lastPreviewRef = useRef<{ draft: Draft; settingsRevision: string | undefined } | null>(null);
  const recipients = [...new Set(settings?.administrators ?? [])];
  const address = recipient && recipients.includes(recipient) ? recipient : recipients[0];
  const dirty = draft.subject !== template.draft.subject || draft.body !== template.draft.body;
  const current = preview?.draft === draft ? preview : undefined;

  useEffect(() => {
    if (!active) return;
    const settingsRevision = settings?.revision;
    if (
      lastPreviewRef.current &&
      lastPreviewRef.current.draft === draft &&
      lastPreviewRef.current.settingsRevision === settingsRevision
    ) {
      return;
    }

    let cancelled = false;
    const runPreview = async () => {
      try {
        const content = await api.settings.previewMailTemplate(draft);
        if (!cancelled) {
          lastPreviewRef.current = { draft, settingsRevision };
          setPreview({ draft, content });
        }
      } catch (error) {
        if (!cancelled) {
          lastPreviewRef.current = null;
          setPreview({ draft, error: getApiErrorMessage(error) });
        }
      }
    };

    // Debounce only while editing a modified draft; unedited tab opens and discards preview immediately.
    if (draft === template.draft) {
      void runPreview();
      return () => { cancelled = true; };
    }

    const timer = window.setTimeout(() => { void runPreview(); }, 300);
    return () => { cancelled = true; window.clearTimeout(timer); };
  }, [active, draft, settings?.revision, template.draft]);

  function edit(changes: Partial<Draft>) {
    setFeedback(undefined);
    setDraft({ ...draft, ...changes });
  }

  function insert(field: string) {
    const name = target.current;
    const input = name === 'body' ? body.current : subject.current;
    if (!input) return;
    const value = draft[name];
    const start = input.selectionStart ?? value.length;
    const end = input.selectionEnd ?? start;
    const token = '{{' + field + '}}';
    edit({ [name]: value.slice(0, start) + token + value.slice(end) });
    requestAnimationFrame(() => { input.focus(); input.setSelectionRange(start + token.length, start + token.length); });
  }

  function published(saved: Template, restoredFrom?: number) {
    cache.setQueryData<Template[]>(queryKey, rows => rows?.map(row => row.draft.kind === saved.draft.kind ? saved : row));
    void cache.invalidateQueries({ queryKey: ['mail-versions', saved.draft.kind] });
    setDraft(saved.draft);
    setHistoryOpen(false);
    setFeedback({ color: 'teal', message: restoredFrom
      ? `Version ${restoredFrom} restored as a new published version.`
      : 'Template saved. Future deliveries will use this version.' });
  }

  async function submit(action: 'save' | 'test') {
    setBusy(action);
    setFeedback(undefined);
    try {
      if (action === 'save') {
        published(await api.settings.saveMailTemplate(draft));
      } else if (settings && address) {
        await api.settings.testMailTemplate(settings.revision, address, draft);
        setFeedback({ color: 'teal', message: `The relay accepted a sample for ${address}. Your saved template is unchanged.` });
      }
    } catch (error) {
      setFeedback({ color: 'red', message: getApiErrorMessage(error) });
    } finally {
      if (action === 'test') void cache.invalidateQueries({ queryKey: ['mail-history'] });
      setBusy(undefined);
    }
  }

  if (historyOpen) {
    return <TemplateHistory template={template} dirty={dirty} onClose={() => setHistoryOpen(false)} onRestore={published} />;
  }

  return <Stack>
    <Group justify="flex-end">
      <Button size="sm" variant="default" disabled={!!busy} onClick={() => setHistoryOpen(true)}>Version history</Button>
    </Group>
    <SimpleGrid cols={{ base: 1, lg: 2 }} spacing="lg">
      <SectionCard title={labels[draft.kind]} description={draft.kind === 'submitted' ? 'Sent to each reviewer mailbox.' : 'Sent to the requester after review.'}>
        <Stack>
          <TextInput label="Subject" ref={subject} value={draft.subject} onFocus={() => { target.current = 'subject'; }}
            disabled={!!busy} maxLength={200} onChange={e => edit({ subject: e.currentTarget.value })} />
          <Textarea label="Message body" ref={body} value={draft.body} onFocus={() => { target.current = 'body'; }}
            autosize minRows={9} maxRows={18} disabled={!!busy} maxLength={8000} onChange={e => edit({ body: e.currentTarget.value })} />
          <Text size="sm" c="dimmed">Place the cursor in the subject or body, then choose a field to insert.</Text>
          <Group gap="xs">
            {template.fields.map(field => <Button variant="light" size="compact-xs" key={field}
              disabled={!!busy} onClick={() => insert(field)}>{'{{' + field + '}}'}</Button>)}
          </Group>
          <Divider />
          <Group justify="space-between">
            <Button variant="subtle" size="xs" disabled={!!busy} onClick={() => edit(template.defaults)}>Restore default</Button>
            <Group gap="xs">
              <Button variant="default" disabled={!dirty || !!busy} onClick={() => edit(template.draft)}>Discard edits</Button>
              <Button loading={busy === 'save'} disabled={!dirty || !current?.content || !!busy} onClick={() => void submit('save')}>Save template</Button>
            </Group>
          </Group>
        </Stack>
      </SectionCard>
      <Stack>
        <SectionCard title="Sample preview" description="Example request for 60 minutes. Times are in UTC.">
          <Stack gap="sm" mih={190}>
            {dirty && <Badge color="orange">Unsaved draft</Badge>}
            {!current && <PreviewPlaceholder />}
            {current?.error && <Alert color="red" title="Check template">{current.error}</Alert>}
            {current?.content && <>
              <Text fw={600} style={{ overflowWrap: 'anywhere' }}>{current.content.subject}</Text>
              <Divider />
              <Text size="sm" style={{ whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>{current.content.body}</Text>
            </>}
          </Stack>
        </SectionCard>
        <SectionCard title="Test this draft" description="Send sample data with a [Test] subject prefix without publishing your edits.">
          {address ? <Group align="end">
            <Select flex={1} label="Test recipient" data={recipients} value={address} onChange={setRecipient} disabled={!!busy} allowDeselect={false} />
            <Button variant="light" loading={busy === 'test'} disabled={!current?.content || !!busy}
              onClick={() => void submit('test')}>Send test email</Button>
          </Group> : <Text size="sm">Add a reviewer mailbox in <Link to="/settings/email">Email settings</Link> to send a test.</Text>}
        </SectionCard>
        {feedback && <Alert color={feedback.color} role="status">{feedback.message}</Alert>}
      </Stack>
    </SimpleGrid>
  </Stack>;
}

function PreviewPlaceholder() {
  return <Stack gap="sm" mih={190} aria-busy>
    <Skeleton height={24} width="65%" />
    <Divider />
    {Array.from({ length: 4 }, (_, i) => <Skeleton key={i} height={16} width={i === 3 ? '45%' : '95%'} />)}
  </Stack>;
}
