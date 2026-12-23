/** The node types the graph can start from, by the prefix of their IDs. */
const GRAPH_NODE = /^(?:th|st|ln|cr|rt)_[A-Za-z0-9]{1,40}$/;

export type ParsedGraph = { readonly kind: "empty" } | { readonly kind: "problem"; readonly node: string } | { readonly kind: "node"; readonly node: string };

/** Reads `?node=`; anything that is not the ID of a node the graph can start from is a problem, and never reaches the API. */
export function parseGraph(params: Record<string, string | string[] | undefined>): ParsedGraph {
  const raw = params["node"];
  const node = (Array.isArray(raw) ? raw[0] : raw)?.trim() ?? "";
  if (node === "") {
    return { kind: "empty" };
  }
  return GRAPH_NODE.test(node) ? { kind: "node", node } : { kind: "problem", node: node.slice(0, 64) };
}
