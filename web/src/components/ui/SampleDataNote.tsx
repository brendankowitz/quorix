/** Says that a page's content is sample data. Outside `/sample` no banner does, and a site without an API shows it there too. */
export function SampleDataNote({ dataIsSample }: { readonly dataIsSample: boolean }) {
  return dataIsSample ? <p className="muted">Sample data {"\u00B7"} illustrative research, not live.</p> : null;
}
