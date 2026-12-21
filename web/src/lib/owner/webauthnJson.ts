// WebAuthn options arrive from the API as JSON with base64url strings where the browser wants bytes, and the
// browser's answer holds bytes where the API wants base64url. PublicKeyCredential.parseCreationOptionsFromJSON and
// toJSON do this conversion, but not in every browser that has passkeys, so it is done here, one way everywhere.

type Json = Record<string, unknown>;

export function base64UrlToBytes(text: string): Uint8Array<ArrayBuffer> {
  const base64 = text.replace(/-/g, "+").replace(/_/g, "/");
  const binary = atob(base64 + "=".repeat((4 - (base64.length % 4)) % 4));
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) {
    bytes[i] = binary.charCodeAt(i);
  }
  return bytes;
}

export function bytesToBase64Url(buffer: ArrayBuffer | Uint8Array): string {
  const bytes = buffer instanceof Uint8Array ? buffer : new Uint8Array(buffer);
  let binary = "";
  for (const byte of bytes) {
    binary += String.fromCharCode(byte);
  }
  return btoa(binary).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}

function descriptors(list: unknown): PublicKeyCredentialDescriptor[] {
  return Array.isArray(list)
    ? list.map((item: Json) => ({ ...(item as unknown as PublicKeyCredentialDescriptor), id: base64UrlToBytes(String(item.id)) }))
    : [];
}

/** The API's `public_key` for a registration, as `navigator.credentials.create` takes it. */
export function toCreationOptions(json: Json): PublicKeyCredentialCreationOptions {
  const user = json.user as Json;
  return {
    ...(json as unknown as PublicKeyCredentialCreationOptions),
    challenge: base64UrlToBytes(String(json.challenge)),
    user: { ...(user as unknown as PublicKeyCredentialUserEntity), id: base64UrlToBytes(String(user.id)) },
    excludeCredentials: descriptors(json.excludeCredentials),
  };
}

/** The API's `public_key` for a sign-in, as `navigator.credentials.get` takes it. */
export function toRequestOptions(json: Json): PublicKeyCredentialRequestOptions {
  return {
    ...(json as unknown as PublicKeyCredentialRequestOptions),
    challenge: base64UrlToBytes(String(json.challenge)),
    allowCredentials: descriptors(json.allowCredentials),
  };
}

/** The browser's credential as the JSON the API verifies (the shape of `PublicKeyCredential.toJSON()`). */
export function credentialToJson(credential: PublicKeyCredential): Json {
  const response = credential.response;
  const common = {
    id: credential.id,
    rawId: bytesToBase64Url(credential.rawId),
    type: credential.type,
    clientExtensionResults: {},
    authenticatorAttachment: credential.authenticatorAttachment ?? undefined,
  };
  if ("attestationObject" in response) {
    const attestation = response as AuthenticatorAttestationResponse;
    return {
      ...common,
      response: {
        clientDataJSON: bytesToBase64Url(attestation.clientDataJSON),
        attestationObject: bytesToBase64Url(attestation.attestationObject),
        transports: typeof attestation.getTransports === "function" ? attestation.getTransports() : [],
      },
    };
  }
  const assertion = response as AuthenticatorAssertionResponse;
  return {
    ...common,
    response: {
      clientDataJSON: bytesToBase64Url(assertion.clientDataJSON),
      authenticatorData: bytesToBase64Url(assertion.authenticatorData),
      signature: bytesToBase64Url(assertion.signature),
      userHandle: assertion.userHandle ? bytesToBase64Url(assertion.userHandle) : undefined,
    },
  };
}
