import { FieldPlaceholder, RowPlaceholders } from '@/components/Loading';
import { lazy, Suspense, useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Alert, Badge, Button, Divider, Group, Menu, Skeleton, SimpleGrid, Stack, Tabs, Text, Textarea, TextInput } from '@mantine/core';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from 'react-router';
import { ErrorState, PageHeader, SectionCard } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { UnsavedChanges } from '@/components/UnsavedChanges';
import { ConfirmModal } from '@/components/ConfirmModal';
import { TestEmailControls } from './TestEmailControls';

// Split TemplateHistory (and templateDiff) into a separate chunk so opening the
// template editor does not ship the diff engine until Version history is opened.
const TemplateHistory = lazy(() =>
  import('./TemplateHistory').then((m) => ({ default: m.TemplateHistory }))
);

type Template = Awaited<ReturnType<typeof api.settings.getMailTemplates>>[number];
type Draft = Template['draft'];
type Kind = Draft['kind'];
type Settings = Awaited<ReturnType<typeof api.settings.getEmailSettings>>;
type Preview = { draft: Draft; settingsRevision?: string; content?: Template['defaults']; error?: string };
const labels = { submitted: 'New request', approved: 'Approved', denied: 'Denied' };
const queryKey = ['mail-templates'];

export default function MailTemplatesPage() {
  const templates = useQuery({ queryKey, queryFn: api.settings.getMailTemplates, refetchOnWindowFocus: false });
  const settings = useQuery({ queryKey: ['email-settings'], queryFn: api.settings.getEmailSettings });
  const [active, setActive] = useState<string>('submitted');
  // Lift unsaved drafts, cached previews, and pending operation state so Tabs can
  // use keepMounted={false} (mounting only the active editor in DOM) without
  // discarding unsaved edits, re-fetching unchanged previews, or losing in-flight
  // save/test busy state when switching tabs.
  const [draftsByKind, setDraftsByKind] = useState<Partial<Record<Kind, Draft>>>({});
  const editedKinds = new Set(templates.data?.filter(({ draft }) => {
    const edited = draftsByKind[draft.kind];
    return edited && edited.revision === draft.revision && (edited.subject !== draft.subject || edited.body !== draft.body);
  }).map(({ draft }) => draft.kind));
  const [previewsByKind, setPreviewsByKind] = useState<Partial<Record<Kind, Preview>>>({});
  const [busyByKind, setBusyByKind] = useState<Partial<Record<Kind, 'test' | 'save'>>>({});
  const [feedbackByKind, setFeedbackByKind] = useState<Partial<Record<Kind, { color: string; message: string }>>>({});

  const updateDraft = useCallback((kind: Kind, next: Draft) => {
    setDraftsByKind((prev) => ({ ...prev, [kind]: next }));
  }, []);

  const updatePreview = useCallback((kind: Kind, next: Preview) => {
    setPreviewsByKind((prev) => ({ ...prev, [kind]: next }));
  }, []);

  const updateBusy = useCallback((kind: Kind, next: 'test' | 'save' | undefined) => {
    setBusyByKind((prev) => ({ ...prev, [kind]: next }));
  }, []);

  const updateFeedback = useCallback((kind: Kind, next: { color: string; message: string } | undefined) => {
    setFeedbackByKind((prev) => ({ ...prev, [kind]: next }));
  }, []);

  return <Stack gap="lg">
    {editedKinds.size > 0 && <UnsavedChanges subject="email" />}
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
    {templates.error && <ErrorState title="Could not load email templates" message={getApiErrorMessage(templates.error)}
      onRetry={() => void templates.refetch()} />}
    {settings.error && <ErrorState title="Could not load email settings" message={getApiErrorMessage(settings.error)}
      onRetry={() => void settings.refetch()} />}
    {templates.data && <Tabs value={active} onChange={value => value && setActive(value)} keepMounted={false}>
      <Tabs.List mb="lg">
        {templates.data.map(({ draft: { kind } }) => <Tabs.Tab key={kind} value={kind} mih={44} px="xs" py={4}
          aria-label={editedKinds.has(kind) ? `${labels[kind]} · Unsaved` : undefined}>
          {labels[kind]}{editedKinds.has(kind) && <Text component="span" display="block" size="xs" fw={600}>Unsaved</Text>}
        </Tabs.Tab>)}
      </Tabs.List>
      {templates.data.map(template => {
        const kind = template.draft.kind;
        const storedDraft = draftsByKind[kind];
        const draft = storedDraft && storedDraft.revision === template.draft.revision ? storedDraft : template.draft;
        return (
          <Tabs.Panel key={kind} value={kind}>
            <Editor
              template={template}
              draft={draft}
              preview={previewsByKind[kind]}
              busy={busyByKind[kind]}
              feedback={feedbackByKind[kind]}
              settings={settings.data}
              onDraftChange={updateDraft}
              onPreviewChange={updatePreview}
              onBusyChange={updateBusy}
              onFeedbackChange={updateFeedback}
            />
          </Tabs.Panel>
        );
      })}
    </Tabs>}
  </Stack>;
}

function Editor({
  template,
  draft,
  preview,
  busy,
  feedback,
  settings,
  onDraftChange,
  onPreviewChange,
  onBusyChange,
  onFeedbackChange,
}: {
  template: Template;
  draft: Draft;
  preview?: Preview;
  busy?: 'test' | 'save';
  feedback?: { color: string; message: string };
  settings?: Settings;
  onDraftChange: (kind: Kind, next: Draft) => void;
  onPreviewChange: (kind: Kind, next: Preview) => void;
  onBusyChange: (kind: Kind, next: 'test' | 'save' | undefined) => void;
  onFeedbackChange: (kind: Kind, next: { color: string; message: string } | undefined) => void;
}) {
  const cache = useQueryClient();
  const [historyOpen, setHistoryOpen] = useState(false);
  const [resetOpen, setResetOpen] = useState(false);
  const [recipient, setRecipient] = useState<string | null>(null);
  const subject = useRef<HTMLInputElement>(null);
  const body = useRef<HTMLTextAreaElement>(null);
  const previewArea = useRef<HTMLDivElement>(null);
  const previewButton = useRef<HTMLButtonElement>(null);
  const previewRef = useRef<Preview | undefined>(preview);
  const recipients = useMemo(() => [...new Set(settings?.administrators ?? [])], [settings?.administrators]);
  const address = recipient && recipients.includes(recipient) ? recipient : recipients[0];
  const dirty = draft.subject !== template.draft.subject || draft.body !== template.draft.body;
  const current = preview?.draft === draft ? preview : undefined;

  useEffect(() => {
    previewRef.current = preview;
  }, [preview]);

  useEffect(() => {
    const settingsRevision = settings?.revision;
    const cached = previewRef.current;
    if (
      cached &&
      cached.content &&
      cached.draft === draft &&
      cached.settingsRevision === settingsRevision
    ) {
      return;
    }

    let cancelled = false;
    const runPreview = async () => {
      try {
        const content = await api.settings.previewMailTemplate(draft);
        if (!cancelled) {
          const next: Preview = { draft, settingsRevision, content };
          previewRef.current = next;
          onPreviewChange(draft.kind, next);
        }
      } catch (error) {
        if (!cancelled) {
          const next: Preview = { draft, settingsRevision, error: getApiErrorMessage(error) };
          previewRef.current = next;
          onPreviewChange(draft.kind, next);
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
  }, [draft, onPreviewChange, settings?.revision, template.draft]);

  function edit(changes: Partial<Draft>) {
    onFeedbackChange(draft.kind, undefined);
    onDraftChange(draft.kind, { ...draft, ...changes });
  }

  function insert(name: 'subject' | 'body', field: string) {
    const input = name === 'body' ? body.current : subject.current;
    if (!input) return;
    const value = draft[name];
    const start = input.selectionStart ?? value.length;
    const end = input.selectionEnd ?? start;
    const token = '{{' + field + '}}';
    edit({ [name]: value.slice(0, start) + token + value.slice(end) });
    requestAnimationFrame(() => { input.focus(); input.setSelectionRange(start + token.length, start + token.length); });
  }

  function insertMenu(name: 'subject' | 'body') {
    if (!template.fields.length) return null;
    return <Menu position="bottom-start" returnFocus={false}>
      <Menu.Target>
        <Button variant="light" size="xs" w="fit-content" disabled={!!busy}>Insert field into {name}</Button>
      </Menu.Target>
      <Menu.Dropdown>
        {template.fields.map(field => <Menu.Item key={field} onClick={() => insert(name, field)}>
          {'{{' + field + '}}'}
        </Menu.Item>)}
      </Menu.Dropdown>
    </Menu>;
  }

  function published(saved: Template, restoredFrom?: number) {
    cache.setQueryData<Template[]>(queryKey, rows => rows?.map(row => row.draft.kind === saved.draft.kind ? saved : row));
    void cache.invalidateQueries({ queryKey: ['mail-versions', saved.draft.kind] });
    onDraftChange(saved.draft.kind, saved.draft);
    setHistoryOpen(false);
    onFeedbackChange(saved.draft.kind, { color: 'teal', message: restoredFrom
      ? `Version ${restoredFrom} restored as a new published version.`
      : 'Template saved. Future deliveries will use this version.' });
  }

  async function submit(action: 'save' | 'test') {
    const kind = draft.kind;
    onBusyChange(kind, action);
    onFeedbackChange(kind, undefined);
    try {
      if (action === 'save') {
        published(await api.settings.saveMailTemplate(draft));
      } else if (settings && address) {
        await api.settings.testMailTemplate(settings.revision, address, draft);
        onFeedbackChange(kind, { color: 'teal', message: `The relay accepted a sample for ${address}. Your saved template is unchanged.` });
      }
    } catch (error) {
      onFeedbackChange(kind, { color: 'red', message: getApiErrorMessage(error) });
    } finally {
      if (action === 'test') void cache.invalidateQueries({ queryKey: ['mail-history'] });
      onBusyChange(kind, undefined);
    }
  }

  if (historyOpen) {
    return (
      <Suspense fallback={<SectionCard title="Version history"><RowPlaceholders rows={4} columns={2} height={36} /></SectionCard>}>
        <TemplateHistory template={template} dirty={dirty} onClose={() => setHistoryOpen(false)} onRestore={published} />
      </Suspense>
    );
  }

  return <Stack>
    <Group justify="flex-end">
      <Button size="sm" variant="default" disabled={!!busy} onClick={() => setHistoryOpen(true)}>Version history</Button>
    </Group>
    <SimpleGrid cols={{ base: 1, lg: 2 }} spacing="lg">
      <SectionCard title={labels[draft.kind]} description={draft.kind === 'submitted' ? 'Sent to each reviewer mailbox.' : 'Sent to the requester after review.'}>
        <Stack>
          <TextInput label="Subject" ref={subject} value={draft.subject}
            disabled={!!busy} maxLength={200} onChange={e => edit({ subject: e.currentTarget.value })} />
          {insertMenu('subject')}
          <Textarea label="Message body" ref={body} value={draft.body}
            autosize minRows={9} maxRows={18} disabled={!!busy} maxLength={8000} onChange={e => edit({ body: e.currentTarget.value })} />
          {insertMenu('body')}
          <Button ref={previewButton} hiddenFrom="lg" variant="default" mih={44}
            onClick={() => previewArea.current?.focus()}>Go to preview and test</Button>
          <Divider />
          <Group justify="space-between">
            <Button variant="subtle" size="xs" disabled={!!busy}
              onClick={() => dirty ? setResetOpen(true) : edit(template.defaults)}>Restore default</Button>
            <ConfirmModal opened={resetOpen} title="Replace your unsaved draft?"
              message="The default subject and message will replace your edits. The published template will stay the same until you save."
              confirmLabel="Replace draft" onClose={() => setResetOpen(false)}
              onConfirm={() => { edit(template.defaults); setResetOpen(false); }} />
            <Group gap="xs">
              <Button variant="default" disabled={!dirty || !!busy} onClick={() => { onFeedbackChange(draft.kind, undefined); onDraftChange(draft.kind, template.draft); }}>Discard edits</Button>
              <Button loading={busy === 'save'} disabled={!dirty || !current?.content || !!busy} onClick={() => void submit('save')}>Save template</Button>
            </Group>
          </Group>
        </Stack>
      </SectionCard>
      <Stack ref={previewArea} tabIndex={-1} role="region" aria-label="Preview and test">
        <SamplePreview current={current} dirty={dirty} />
        <SectionCard title="Test this draft" description="Send sample data with a [Test] subject prefix without publishing your edits.">
          {address ? <TestEmailControls recipients={recipients} address={address} onChange={setRecipient}
            sending={busy === 'test'} disabled={!!busy} canSend={!!current?.content} onSend={() => void submit('test')} />
            : settings && <Text size="sm">Add a reviewer mailbox in <Link to="/settings/email">Email settings</Link> to send a test.</Text>}
        </SectionCard>
        {feedback && <Alert color={feedback.color} role="status">{feedback.message}</Alert>}
        <Button hiddenFrom="lg" variant="default" mih={44}
          onClick={() => previewButton.current?.focus()}>Back to editor</Button>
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

function SamplePreview({ current, dirty }: { current?: Preview; dirty: boolean }) {
  return <SectionCard title="Sample preview" description="Example request for 60 minutes. Times are in UTC.">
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
  </SectionCard>;
}
