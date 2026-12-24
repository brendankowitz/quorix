import { createHmac, randomBytes } from "node:crypto";
import { isIP } from "node:net";
import { headers } from "next/headers";

/**
 * The network of the visitor a forwarded-for header names: an IPv4 address, or an IPv6 /64, since one subscriber may
 * use every address in it. The API counts its callers the same way (`ClientNetwork`).
 *
 * Only the last entry is read. The Container Apps ingress, the one proxy in front of this server, adds it itself;
 * the entries before it are the client's own words. A proxy or CDN put in front of the ingress would make its own
 * address the last entry, and all its visitors one network: change this function with it.
 *
 * `undefined` when there is no usable address. Without the header Next.js fills in the address of the connection,
 * which is a loopback one in a local run.
 */
export function networkOf(forwardedFor: string | null): string | undefined {
  const last = forwardedFor?.split(",").at(-1)?.trim() ?? "";
  // An address may carry a port: 203.0.113.7:4711 or [2001:db8::1]:4711.
  const address = /^\[(.+)\](?::\d+)?$/.exec(last)?.[1] ?? /^([\d.]+):\d+$/.exec(last)?.[1] ?? last;
  switch (isIP(address)) {
    case 4:
      return ipv4Network(address);
    case 6:
      return ipv6Network(address);
    default:
      return undefined;
  }
}

function ipv4Network(address: string): string | undefined {
  return address.startsWith("127.") ? undefined : address;
}

function ipv6Network(address: string): string | undefined {
  if (address.includes("%")) {
    return undefined; // An address with a zone belongs to a local link, not to a visitor.
  }
  // The URL parser gives the one short spelling, in lower case and without a dotted part.
  const [head = "", tail] = new URL(`http://[${address}]`).hostname.slice(1, -1).split("::");
  const groups = (part: string) => (part === "" ? [] : part.split(":").map((group) => parseInt(group, 16)));
  const start = groups(head);
  const end = groups(tail ?? "");
  const all = [...start, ...Array<number>(8 - start.length - end.length).fill(0), ...end];

  if (all.slice(0, 5).every((group) => group === 0) && all[5] === 0xffff) {
    return ipv4Network([all[6]! >> 8, all[6]! & 0xff, all[7]! >> 8, all[7]! & 0xff].join("."));
  }
  if (all.slice(0, 7).every((group) => group === 0) && all[7] === 1) {
    return undefined;
  }
  return `${all.slice(0, 4).map((group) => group.toString(16)).join(":")}::/64`;
}

const hashKey = randomBytes(32);

/**
 * A name for the visitor's network that holds no address: a hash under a random key of this process, as the API's own
 * counters use. `undefined` when the request names no address. Reads the request's headers, so call it only where a
 * page is rendered per request anyway.
 */
export async function visitorKey(): Promise<string | undefined> {
  return visitorKeyOf((await headers()).get("x-forwarded-for"));
}

/** {@link visitorKey} for a request at hand, as the proxy has. */
export function visitorKeyOf(forwardedFor: string | null): string | undefined {
  const network = networkOf(forwardedFor);
  return network === undefined ? undefined : createHmac("sha256", hashKey).update(network).digest("base64");
}
