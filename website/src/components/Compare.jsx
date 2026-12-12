// Put each project's official logo file in public/logos/. Until then its first letter shows.
const APPS = [
  { name: "Move It", logo: "logo.png" },
  { name: "LocalSend", logo: "logos/localsend.png" },
  { name: "AlterSend", logo: "logos/altersend.png" },
  { name: "PairDrop", logo: "logos/pairdrop.png" },
];
const ROWS = [
  ["Open source", true, true, true, true],
  ["Works over internet", true, false, true, true],
  ["No account", true, true, true, true],
  ["Unlimited file size", true, true, true, true],
  ["Send folders", true, true, true, true],
  ["Move a whole Windows PC", true, false, false, false],
  ["Chat with device groups", true, false, false, false],
  ["Cleanup, backup and driver tools", true, false, false, false],
];

const Mark = ({ on }) => (
  <svg className={on ? "yes" : "no"} viewBox="0 0 24 24" width="20" height="20" role="img" aria-label={on ? "Yes" : "No"}>
    <path d={on ? "M5 12.5l4.5 4.5L19 7.5" : "M7 7l10 10M17 7L7 17"} fill="none" stroke="currentColor" strokeWidth="2.4" strokeLinecap="round" strokeLinejoin="round" />
  </svg>
);

const Logo = ({ app }) => (
  <span className="cmp-app">
    <span className="cmp-logo" data-letter={app.name[0]}>
      <img src={app.logo} alt="" onError={(e) => { e.currentTarget.parentNode.classList.add("missing"); }} />
    </span>
    {app.name}
  </span>
);

export default function Compare() {
  return (
    <section id="compare"><div className="wrap">
      <div className="head">
        <h2>How Move It compares</h2>
        <p className="lead2">More than sending files between Windows and Android.</p>
      </div>
      <div className="cmp">
        <table>
          <thead><tr><td />{APPS.map((a) => <th scope="col" key={a.name}><Logo app={a} /></th>)}</tr></thead>
          <tbody>
            {ROWS.map(([f, ...v]) => <tr key={f}><th scope="row">{f}</th>{v.map((x, i) => <td key={APPS[i].name}><Mark on={x} /></td>)}</tr>)}
            <tr>
              <th scope="row">Platforms</th>
              <td>Windows, Android<small>Penguin’s still packing 🐧</small></td>
              <td>Windows, Mac, Linux, iOS, Android</td>
              <td>Windows, Mac, Linux, iOS, Android</td>
              <td>Any browser</td>
            </tr>
          </tbody>
          <tfoot><tr><td /><td><a className="cmp-btn" href="#download">Try now</a></td><td colSpan="3" /></tr></tfoot>
        </table>
      </div>
      <p className="cmp-note">Compared in December 2026. Features of other apps can change.</p>
    </div></section>
  );
}
