import { describe, expect, it } from "vitest";
import { helpUrl } from "./help";

describe("helpUrl", () => {
  it("opens the guide in the app's language", () => {
    expect(helpUrl("en")).toBe("/help/");
    expect(helpUrl("en-GB")).toBe("/help/");
    expect(helpUrl("nl")).toBe("/help/nl/");
    expect(helpUrl("nl-BE")).toBe("/help/nl/");
  });
});
