import type { ReactNode } from 'react'

// Small line icons. Each is decoration: the control it sits in carries the label.

function Icon({ children, size = 16 }: { children: ReactNode; size?: number }) {
  return (
    <svg
      className="icon"
      width={size}
      height={size}
      viewBox="0 0 16 16"
      fill="none"
      stroke="currentColor"
      strokeWidth="1.5"
      strokeLinecap="round"
      strokeLinejoin="round"
      aria-hidden="true"
      focusable="false"
    >
      {children}
    </svg>
  )
}

export const WarehouseIcon = () => (
  <Icon>
    <path d="M1.5 13.5V6L8 2.5 14.5 6v7.5M4.5 13.5v-5h7v5M4.5 10.25h7M4.5 12h7" />
  </Icon>
)

export const SlidersIcon = () => (
  <Icon>
    <path d="M2 4.5h6.5M12 4.5h2M2 11.5h2M7.5 11.5H14" />
    <circle cx="10.25" cy="4.5" r="1.75" />
    <circle cx="5.75" cy="11.5" r="1.75" />
  </Icon>
)

export const HierarchyIcon = () => (
  <Icon>
    <circle cx="8" cy="3.75" r="1.75" />
    <circle cx="3.75" cy="12.25" r="1.75" />
    <circle cx="12.25" cy="12.25" r="1.75" />
    <path d="M7.22 5.31 4.53 10.69M8.78 5.31l2.69 5.38" />
  </Icon>
)

export const FlowIcon = () => (
  <Icon>
    <rect x="2" y="2" width="5" height="4.5" rx="1" />
    <rect x="9" y="9.5" width="5" height="4.5" rx="1" />
    <path d="M4.5 6.5v3.75a1.5 1.5 0 0 0 1.5 1.5h3" />
  </Icon>
)

export const TableIcon = () => (
  <Icon>
    <rect x="2" y="2.5" width="12" height="11" rx="1.5" />
    <path d="M2 6.5h12M2 10h12M6.5 6.5v7" />
  </Icon>
)

/** Sheets lying on one another, for what is laid over the data. */
export const LayersIcon = () => (
  <Icon>
    <path d="M8 2 2 5l6 3 6-3-6-3ZM2 8l6 3 6-3M2 11l6 3 6-3" />
  </Icon>
)

/** A sheet with bars of different heights, for what is laid out to be read. */
export const ReportIcon = () => (
  <Icon>
    <path d="M3.5 2h9v12h-9zM6 11.5V9M8 11.5V5M10 11.5V7.5" />
  </Icon>
)

export const ServerIcon = () => (
  <Icon>
    <rect x="2" y="2.5" width="12" height="4.5" rx="1.25" />
    <rect x="2" y="9" width="12" height="4.5" rx="1.25" />
    <path d="M4.75 4.75h.01M4.75 11.25h.01M7.5 4.75h4M7.5 11.25h4" />
  </Icon>
)

export const DatabaseIcon = () => (
  <Icon>
    <ellipse cx="8" cy="4" rx="5" ry="2" />
    <path d="M3 4v8c0 1.1 2.24 2 5 2s5-.9 5-2V4M3 8c0 1.1 2.24 2 5 2s5-.9 5-2" />
  </Icon>
)

export const UserIcon = () => (
  <Icon>
    <circle cx="8" cy="5.5" r="2.5" />
    <path d="M3 13.5c.6-2.4 2.5-3.5 5-3.5s4.4 1.1 5 3.5" />
  </Icon>
)

export const SignInIcon = () => (
  <Icon>
    <path d="M9.5 2.5h3a1 1 0 0 1 1 1v9a1 1 0 0 1-1 1h-3M6.5 5l3 3-3 3M9.5 8h-7" />
  </Icon>
)

export const SignOutIcon = () => (
  <Icon>
    <path d="M6.5 2.5h-3a1 1 0 0 0-1 1v9a1 1 0 0 0 1 1h3M10.5 5l3 3-3 3M13.5 8h-7" />
  </Icon>
)

export const PlusIcon = () => (
  <Icon>
    <path d="M8 3v10M3 8h10" />
  </Icon>
)

/** A file going up, for bringing one in. */
export const UploadIcon = () => (
  <Icon>
    <path d="M8 10.5v-8M5 5.5l3-3 3 3M2.5 10.5v2a1 1 0 0 0 1 1h9a1 1 0 0 0 1-1v-2" />
  </Icon>
)

/** Rows of cells, for typing or pasting several rows at once. */
export const RowsIcon = () => (
  <Icon>
    <rect x="2" y="2.5" width="12" height="11" rx="1.5" />
    <path d="M2 6.25h12M2 9.75h12M6 2.5v11M10 2.5v11" />
  </Icon>
)

export const SearchIcon = () => (
  <Icon>
    <circle cx="7" cy="7" r="4.25" />
    <path d="m10.25 10.25 3.25 3.25" />
  </Icon>
)

export const CloseIcon = () => (
  <Icon>
    <path d="m4 4 8 8M12 4l-8 8" />
  </Icon>
)

export const PencilIcon = () => (
  <Icon>
    <path d="M10.5 2.75 13.25 5.5 5.5 13.25 2.5 13.5l.25-3z" />
  </Icon>
)

export const TrashIcon = () => (
  <Icon>
    <path d="M2.5 4.5h11M6 4.5V3h4v1.5M4 4.5l.6 8.5h6.8l.6-8.5M6.75 7v4M9.25 7v4" />
  </Icon>
)

export const HistoryIcon = () => (
  <Icon>
    <path d="M2.5 8a5.5 5.5 0 1 0 1.7-4" />
    <path d="M2.25 2.5v2.25H4.5M8 5v3.25l2 1.25" />
  </Icon>
)

/** A label to hang on something, for what it is called. */
export const TagIcon = () => (
  <Icon>
    <path d="M2.5 3.5v3.6a1 1 0 0 0 .3.7l5.9 5.9a1 1 0 0 0 1.4 0l3.6-3.6a1 1 0 0 0 0-1.4L7.8 2.8a1 1 0 0 0-.7-.3H3.5a1 1 0 0 0-1 1z" />
    <circle cx="5.5" cy="5.5" r="1" />
  </Icon>
)

export const KeyIcon = () => (
  <Icon size={13}>
    <circle cx="5" cy="11" r="2.75" />
    <path d="m7 9 6-6M10.5 5.5l2 2M12.5 3.5l1 1" />
  </Icon>
)

export const ChatIcon = () => (
  <Icon size={13}>
    <path d="M2.5 3.5h11v7.5h-6l-3 2.5v-2.5h-2z" />
    <path d="M5.5 6.25h5M5.5 8.5h3" />
  </Icon>
)

/** The agent, in the navigation and at the head of its panel: a spark of magic, with a smaller one beside it. */
export const MagicIcon = () => (
  <Icon>
    <path d="M6.5 4c.5 3 2 4.5 5 5-3 .5-4.5 2-5 5-.5-3-2-4.5-5-5 3-.5 4.5-2 5-5z" />
    <path d="M12.5 1.5v4M10.5 3.5h4" />
  </Icon>
)

/** A page with a panel docked to its right. */
export const DockRightIcon = () => (
  <Icon size={14}>
    <rect x="2" y="3" width="12" height="10" rx="1.5" />
    <path d="M10 3v10" />
  </Icon>
)

/** A page with a panel docked under it. */
export const DockBottomIcon = () => (
  <Icon size={14}>
    <rect x="2" y="3" width="12" height="10" rx="1.5" />
    <path d="M2 9.5h12" />
  </Icon>
)

export const ArrowUpIcon = () => (
  <Icon size={12}>
    <path d="M8 13V3M4 7l4-4 4 4" />
  </Icon>
)

export const ArrowDownIcon = () => (
  <Icon size={12}>
    <path d="M8 3v10M4 9l4 4 4-4" />
  </Icon>
)

export const ChevronLeftIcon = () => (
  <Icon>
    <path d="m10 3-5 5 5 5" />
  </Icon>
)

export const ChevronRightIcon = () => (
  <Icon>
    <path d="m6 3 5 5-5 5" />
  </Icon>
)

export const FolderIcon = () => (
  <Icon>
    <path d="M2 4.5a1 1 0 0 1 1-1h3.2l1.5 1.75H13a1 1 0 0 1 1 1v6.25a1 1 0 0 1-1 1H3a1 1 0 0 1-1-1z" />
  </Icon>
)

/** A sheet with its corner turned down, for files. */
export const FileIcon = () => (
  <Icon>
    <path d="M4.5 2h4.75L12 4.75V13.5a.5.5 0 0 1-.5.5h-7a.5.5 0 0 1-.5-.5v-11a.5.5 0 0 1 .5-.5ZM9 2.25V5h2.75" />
  </Icon>
)

/** A paper plane, for sending what was written. */
export const SendIcon = () => (
  <Icon>
    <path d="M14 2 7.25 8.75M14 2 9.75 14l-2.5-5.25L2 6.25 14 2Z" />
  </Icon>
)

/** A filled square, for stopping what is going on. */
export const StopIcon = () => (
  <Icon>
    <rect x="4" y="4" width="8" height="8" rx="1.5" fill="currentColor" />
  </Icon>
)
