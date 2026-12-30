import { NativeSelect, Tabs } from '@mantine/core';
import { useUncontrolled } from '@mantine/hooks';
import type { ReactNode } from 'react';

export function SectionTabs({ label, sections, value, onChange, children }: {
  label: string;
  sections: { value: string; label: string }[];
  value?: string;
  onChange?: (value: string) => void;
  children: ReactNode;
}) {
  const [selected, select] = useUncontrolled({ value, onChange, defaultValue: sections[0].value });
  const active = sections.some(section => section.value === selected) ? selected : sections[0].value;
  return (
    <Tabs value={active} onChange={tab => tab && select(tab)} color="blue" keepMounted={false} keepMountedMode="display-none">
      <NativeSelect hiddenFrom="md" label={label} mb="lg" value={active} data={sections}
        onChange={event => select(event.currentTarget.value)} />
      <Tabs.List visibleFrom="md" mb="lg" aria-label={label}>
        {sections.map(section => <Tabs.Tab key={section.value} value={section.value}>{section.label}</Tabs.Tab>)}
      </Tabs.List>
      {children}
    </Tabs>
  );
}
