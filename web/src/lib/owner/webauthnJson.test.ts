import { describe, expect, it } from "vitest";
import { base64UrlToBytes, bytesToBase64Url, credentialToJson, toCreationOptions, toRequestOptions } from "./webauthnJson";

describe("base64url", () => {
  it.each([[[]], [[0]], [[255, 254]], [[251, 255, 190]], [[1, 2, 3, 4, 5]]])("round-trips %j without padding or + /", (bytes) => {
    const text = bytesToBase64Url(new Uint8Array(bytes));
    expect(text).not.toMatch(/[+/=]/);
    expect([...base64UrlToBytes(text)]).toEqual(bytes);
  });

  it("reads the URL alphabet", () => {
    expect([...base64UrlToBytes("-_-_")]).toEqual([251, 255, 191]);
  });
});

describe("toCreationOptions", () => {
  it("turns the challenge, the user ID and excluded credentials into bytes and keeps the rest", () => {
    const options = toCreationOptions({
      rp: { id: "quorix.example", name: "Quorix" },
      user: { id: "AQID", name: "Acme", displayName: "Acme" },
      challenge: "BAUG",
      pubKeyCredParams: [{ type: "public-key", alg: -7 }],
      excludeCredentials: [{ type: "public-key", id: "BwgJ" }],
      authenticatorSelection: { userVerification: "required", residentKey: "required" },
    });
    expect([...(options.challenge as Uint8Array)]).toEqual([4, 5, 6]);
    expect([...(options.user.id as Uint8Array)]).toEqual([1, 2, 3]);
    expect([...(options.excludeCredentials![0]!.id as Uint8Array)]).toEqual([7, 8, 9]);
    expect(options.rp.id).toBe("quorix.example");
    expect(options.authenticatorSelection?.userVerification).toBe("required");
  });
});

describe("toRequestOptions", () => {
  it("turns the challenge into bytes and allows any discoverable credential when none is listed", () => {
    const options = toRequestOptions({ challenge: "BAUG", rpId: "quorix.example", userVerification: "required" });
    expect([...(options.challenge as Uint8Array)]).toEqual([4, 5, 6]);
    expect(options.allowCredentials).toEqual([]);
    expect(options.rpId).toBe("quorix.example");
  });
});

describe("credentialToJson", () => {
  const buffer = (...bytes: number[]) => new Uint8Array(bytes).buffer;

  it("writes a new credential as the API reads it", () => {
    const json = credentialToJson({
      id: "AQI",
      rawId: buffer(1, 2),
      type: "public-key",
      authenticatorAttachment: "platform",
      response: { clientDataJSON: buffer(3), attestationObject: buffer(4), getTransports: () => ["internal"] },
    } as unknown as PublicKeyCredential);
    expect(json).toEqual({
      id: "AQI",
      rawId: "AQI",
      type: "public-key",
      clientExtensionResults: {},
      authenticatorAttachment: "platform",
      response: { clientDataJSON: "Aw", attestationObject: "BA", transports: ["internal"] },
    });
  });

  it("writes an assertion with its user handle", () => {
    const json = credentialToJson({
      id: "AQI",
      rawId: buffer(1, 2),
      type: "public-key",
      authenticatorAttachment: null,
      response: { clientDataJSON: buffer(3), authenticatorData: buffer(5), signature: buffer(6), userHandle: buffer(7) },
    } as unknown as PublicKeyCredential);
    expect(json.response).toEqual({ clientDataJSON: "Aw", authenticatorData: "BQ", signature: "Bg", userHandle: "Bw" });
  });
});
