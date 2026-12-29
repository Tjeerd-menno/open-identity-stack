import { ActionIcon, Menu } from '@mantine/core';
import { useState } from 'react';
import { Icon, type IconName } from './Icon';

export type RowMenuItem =
  | { separator: true }
  | {
      separator?: false;
      label: string;
      icon: IconName;
      onClick?: () => void;
      danger?: boolean;
      disabled?: boolean;
    };

/** The standard per-row overflow ("kebab") menu used across every list table. */
export function RowMenu({ items, label = 'Row actions' }: { items: RowMenuItem[]; label?: string }) {
  const [mounted, setMounted] = useState(false);
  const [opened, setOpened] = useState(false);

  // Defer mounting Mantine's Menu/Popover/Floating UI stack until the operator
  // interacts with this row's menu trigger so 25–100 row tables avoid creating
  // an idle popover instance for every row on initial render.
  if (!mounted) {
    return (
      <ActionIcon
        aria-expanded={false}
        aria-haspopup="menu"
        aria-label={label}
        color="gray"
        variant="subtle"
        onClick={(event) => {
          event.stopPropagation();
          setMounted(true);
          setOpened(true);
        }}
        onKeyDown={(event) => {
          if (event.key === 'ArrowDown') {
            event.preventDefault();
            event.stopPropagation();
            setMounted(true);
            setOpened(true);
          }
        }}
      >
        <Icon name="ellipsis-vertical" size={16} />
      </ActionIcon>
    );
  }

  return (
    <Menu opened={opened} onChange={setOpened} position="bottom-end" shadow="md" width={196} withinPortal>
      <Menu.Target>
        <ActionIcon
          aria-label={label}
          color="gray"
          variant="subtle"
          onClick={(event) => event.stopPropagation()}
        >
          <Icon name="ellipsis-vertical" size={16} />
        </ActionIcon>
      </Menu.Target>
      <Menu.Dropdown onClick={(event) => event.stopPropagation()}>
        {items.map((item, index) =>
          'separator' in item && item.separator ? (
            <Menu.Divider key={`sep-${index}`} />
          ) : (
            <Menu.Item
              key={item.label}
              color={item.danger ? 'red' : undefined}
              disabled={item.disabled}
              leftSection={<Icon name={item.icon} size={15} />}
              onClick={(event) => {
                event.stopPropagation();
                item.onClick?.();
              }}
            >
              {item.label}
            </Menu.Item>
          )
        )}
      </Menu.Dropdown>
    </Menu>
  );
}
