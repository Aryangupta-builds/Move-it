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
