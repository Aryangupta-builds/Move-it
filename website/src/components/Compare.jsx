const APPS = ["Move It", "LocalSend", "AlterSend", "PairDrop"];
const ROWS = [
  ["Free and open source", "Yes", "Yes", "Yes", "Yes"],
  ["Windows and Android", "Yes", "Yes", "Yes", "In a browser"],
  ["Move a whole Windows PC", "Yes", "No", "No", "No"],
  ["Chat with device groups", "Yes", "No", "No", "No"],
  ["Cleanup, backup and driver tools", "Yes", "No", "No", "No"],
  ["macOS, Linux and iPhone", "Not yet. The apple hasn’t fallen on our head, and the penguin isn’t returning our calls 🍎🐧", "Yes", "Yes", "Yes"],
];

export default function Compare() {
  return (
    <section id="compare"><div className="wrap">
      <div className="head">
        <h2>How Move It compares</h2>
        <p className="lead2">Move It does more than send files between Windows and Android. If you need Apple or Linux, pick one of the others.</p>
      </div>
      <div className="cmp">
        <table>
          <thead><tr><th scope="col">Feature</th>{APPS.map((a) => <th scope="col" key={a}>{a}</th>)}</tr></thead>
          <tbody>{ROWS.map(([f, ...v]) => <tr key={f}><th scope="row">{f}</th>{v.map((x, i) => <td key={APPS[i]}>{x}</td>)}</tr>)}</tbody>
        </table>
      </div>
      <p>Compared in December 2026. Features of other apps can change.</p>
    </div></section>
  );
}
