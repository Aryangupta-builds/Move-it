// small line icons, one style (24px grid, 2px round stroke)
const base = { viewBox: "0 0 24 24", fill: "none", stroke: "currentColor", strokeWidth: 2, strokeLinecap: "round", strokeLinejoin: "round", "aria-hidden": true };
export const Download = (p) => <svg {...base} {...p}><path d="M12 4v11M7 11l5 5 5-5M5 20h14" /></svg>;
export const Link = (p) => <svg {...base} {...p}><path d="M10 14a4 4 0 0 0 5.6 0l3-3a4 4 0 0 0-5.6-5.6l-1 1M14 10a4 4 0 0 0-5.6 0l-3 3a4 4 0 0 0 5.6 5.6l1-1" /></svg>;
export const Files = (p) => <svg {...base} {...p}><path d="M4 6a2 2 0 0 1 2-2h4l2 2h6a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2z" /></svg>;
export const Bolt = (p) => <svg {...base} {...p}><path d="M13 3L5 14h6l-1 7 8-11h-6z" /></svg>;
export const Check = (p) => <svg {...base} {...p}><path d="M5 12l5 5 9-10" /></svg>;
export const Wifi = (p) => <svg {...base} {...p}><path d="M2 9a15 15 0 0 1 20 0M5 12.5a10 10 0 0 1 14 0M8.5 16a5 5 0 0 1 7 0" /><circle cx="12" cy="19.5" r="1" fill="currentColor" /></svg>;
export const Usb = (p) => <svg {...base} {...p}><path d="M12 3v14M12 17a2.5 2.5 0 1 0 0 5 2.5 2.5 0 0 0 0-5zM12 9l4-2v3M12 12l-4-2V8" /><rect x="14.5" y="3.5" width="3" height="3" /></svg>;
export const Qr = (p) => <svg {...base} {...p}><rect x="3" y="3" width="7" height="7" rx="1" /><rect x="14" y="3" width="7" height="7" rx="1" /><rect x="3" y="14" width="7" height="7" rx="1" /><path d="M14 14h3v3h-3zM20 14v1M14 20h1M18 18v3h3" /></svg>;
export const Folder = (p) => <svg {...base} {...p}><path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z" /></svg>;
export const History = (p) => <svg {...base} {...p}><path d="M3 12a9 9 0 1 0 3-6.7L3 8M3 3v5h5M12 7v5l3 2" /></svg>;
export const Gauge = (p) => <svg {...base} {...p}><path d="M4 18a9 9 0 1 1 16 0M12 14l4-5" /></svg>;
export const Lock = (p) => <svg {...base} {...p}><rect x="5" y="11" width="14" height="9" rx="2" /><path d="M8 11V8a4 4 0 0 1 8 0v3" /></svg>;
export const Select = (p) => <svg {...base} {...p}><rect x="4" y="4" width="16" height="16" rx="3" /><path d="M8 12l3 3 5-6" /></svg>;
export const Play = (p) => <svg {...base} {...p}><circle cx="12" cy="12" r="9" /><path d="M10 8.5l5 3.5-5 3.5z" /></svg>;
export const Cross = (p) => <svg {...base} {...p}><path d="M6 6l12 12M18 6L6 18" /></svg>;
export const Phone = (p) => <svg {...base} {...p}><rect x="7" y="2.5" width="10" height="19" rx="2.5" /><path d="M11 18.5h2" /></svg>;
export const Laptop = (p) => <svg {...base} {...p}><rect x="4.5" y="5" width="15" height="10.5" rx="1.8" /><path d="M2.5 19h19" /></svg>;
export const Disk = (p) => <svg {...base} {...p}><ellipse cx="12" cy="6" rx="8" ry="3" /><path d="M4 6v6c0 1.7 3.6 3 8 3s8-1.3 8-3V6M4 12v6c0 1.7 3.6 3 8 3s8-1.3 8-3v-6" /></svg>;
export const Sparkle = (p) => <svg {...base} {...p}><path d="M12 3l1.8 5.2L19 10l-5.2 1.8L12 17l-1.8-5.2L5 10l5.2-1.8zM19 16l.8 2.2L22 19l-2.2.8L19 22l-.8-2.2L16 19l2.2-.8z" /></svg>;
export const Sort = (p) => <svg {...base} {...p}><path d="M4 6h16M4 12h10M4 18h6" /></svg>;
export const Sync = (p) => <svg {...base} {...p}><path d="M20 11a8 8 0 0 0-14-4L4 9M4 4v5h5M4 13a8 8 0 0 0 14 4l2-2M20 20v-5h-5" /></svg>;
export const Clock = (p) => <svg {...base} {...p}><circle cx="12" cy="12" r="9" /><path d="M12 7v5l3 2" /></svg>;
export const Shield = (p) => <svg {...base} {...p}><path d="M12 3l7 3v5c0 4.5-3 8.3-7 10-4-1.7-7-5.5-7-10V6z" /><path d="M9 12l2.2 2.2L15.5 10" /></svg>;
export const Resume = (p) => <svg {...base} {...p}><path d="M5 12a7 7 0 1 1 2.1 5M5 6v6h6" /></svg>;
export const Drive = (p) => <svg {...base} {...p}><rect x="3" y="8" width="18" height="9" rx="2.5" /><path d="M7 12.5h.01M11 12.5h6" /></svg>;
export const Apps = (p) => <svg {...base} {...p}><rect x="4" y="4" width="6.5" height="6.5" rx="1.5" /><rect x="13.5" y="4" width="6.5" height="6.5" rx="1.5" /><rect x="4" y="13.5" width="6.5" height="6.5" rx="1.5" /><path d="M16.7 13.5v6.5M13.5 16.7H20" /></svg>;
export const Refresh = (p) => <svg {...base} {...p}><path d="M20 12a8 8 0 1 1-2.5-5.8M20 4v5h-5" /><path d="M12 8v4l2.5 1.5" /></svg>;

export const Globe = (p) => <svg {...base} {...p}><circle cx="12" cy="12" r="9" /><path d="M3 12h18M12 3c2.5 2.6 3.8 5.6 3.8 9s-1.3 6.4-3.8 9c-2.5-2.6-3.8-5.6-3.8-9S9.5 5.6 12 3z" /></svg>;

const solid = { viewBox: "0 0 24 24", fill: "currentColor", "aria-hidden": true };
export const WindowsLogo = (p) => <svg {...solid} {...p}><path d="M3 5.6l8.1-1.1v7.2H3zM12.2 4.4L21 3.2v8.5h-8.8zM3 12.6h8.1v7.2L3 18.7zM12.2 12.6H21v8.6l-8.8-1.2z" /></svg>;
export const Windows11Logo = (p) => <svg {...solid} {...p}><path d="M3 3h8.4v8.4H3zM12.6 3H21v8.4h-8.4zM3 12.6h8.4V21H3zM12.6 12.6H21V21h-8.4z" /></svg>;
export const AndroidLogo = (p) => (
  <svg {...solid} {...p}>
    <path d="M6.3 8.6a5.7 5.7 0 0 1 11.4 0z" />
    <path d="M6.3 9.6h11.4V17a1 1 0 0 1-1 1H15v3.1a1.15 1.15 0 0 1-2.3 0V18h-1.4v3.1a1.15 1.15 0 0 1-2.3 0V18H7.3a1 1 0 0 1-1-1z" />
    <rect x="2.7" y="9.6" width="2.2" height="6.6" rx="1.1" /><rect x="19.1" y="9.6" width="2.2" height="6.6" rx="1.1" />
    <path d="M8.4 3.2l1.2 1.7M15.6 3.2l-1.2 1.7" stroke="currentColor" strokeWidth="1.2" strokeLinecap="round" fill="none" />
    <circle cx="9.5" cy="6.3" r=".75" fill="var(--eye,var(--bg))" /><circle cx="14.5" cy="6.3" r=".75" fill="var(--eye,var(--bg))" />
  </svg>
);
export const Cpu = (p) => <svg {...base} {...p}><rect x="6" y="6" width="12" height="12" rx="2" /><rect x="9.5" y="9.5" width="5" height="5" rx="1" /><path d="M9 2.5V6M15 2.5V6M9 18v3.5M15 18v3.5M2.5 9H6M2.5 15H6M18 9h3.5M18 15h3.5" /></svg>;
export const Pulse = (p) => <svg {...base} {...p}><path d="M3 12h4l2.5-6 4 12 2.5-6H21" /></svg>;
export const Bell = (p) => <svg {...base} {...p}><path d="M6 17V11a6 6 0 0 1 12 0v6l1.5 2h-15zM10 21h4" /></svg>;
export const CloudOff = (p) => <svg {...base} {...p}><path d="M7 18a4.5 4.5 0 0 1-.8-8.9A6 6 0 0 1 17.6 8 4.5 4.5 0 0 1 17.5 18zM3.5 3.5l17 17" /></svg>;
export const Gift = (p) => <svg {...base} {...p}><rect x="3.5" y="8.5" width="17" height="4" rx="1" /><path d="M5 12.5V20h14v-7.5M12 8.5V20M12 8.5C10 8.5 8 7.5 8 6a2 2 0 0 1 4 0M12 8.5c2 0 4-1 4-2.5a2 2 0 0 0-4 0" /></svg>;
