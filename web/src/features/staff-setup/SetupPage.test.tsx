import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { createMemoryRouter, RouterProvider } from "react-router";
import { afterEach, describe, expect, it, vi } from "vitest";

import { SetupPage } from "./SetupPage";

function renderAt(path: string) {
  const router = createMemoryRouter(
    [
      { path: "/setup", element: <SetupPage /> },
      { path: "/login", element: <p>login page</p> },
    ],
    { initialEntries: [path] },
  );
  render(<RouterProvider router={router} />);
  return router;
}

function mockFetch(status: number, body?: unknown) {
  const spy = vi.fn(() =>
    Promise.resolve(
      new Response(body === undefined ? null : JSON.stringify(body), {
        status,
        headers: { "Content-Type": "application/json" },
      }),
    ),
  );
  vi.stubGlobal("fetch", spy);
  return spy;
}

function fields() {
  const inputs = document.querySelectorAll<HTMLInputElement>("input[type=password]");
  const [password, confirm] = Array.from(inputs);
  if (!password || !confirm) throw new Error("password fields not rendered");
  return { password, confirm };
}

afterEach(() => {
  vi.unstubAllGlobals();
});

describe("SetupPage", () => {
  it("shows an alert when the link has no token", () => {
    renderAt("/setup");
    expect(screen.getByRole("alert")).toBeInTheDocument();
    expect(screen.queryByRole("button")).not.toBeInTheDocument();
  });

  it("rejects mismatched passwords without calling the API", async () => {
    const fetchSpy = mockFetch(204);
    const user = userEvent.setup();
    renderAt("/setup?token=abc");

    const { password, confirm } = fields();
    await user.type(password, "Password123!");
    await user.type(confirm, "Different123!");
    await user.click(screen.getByRole("checkbox"));
    await user.click(screen.getByRole("button", { name: /./ }));

    expect(await screen.findByRole("alert")).toBeInTheDocument();
    expect(fetchSpy).not.toHaveBeenCalled();
  });

  it("submits token, password and terms then goes to login with a success flag", async () => {
    const fetchSpy = mockFetch(204);
    const user = userEvent.setup();
    const router = renderAt("/setup?token=abc-123");

    const { password, confirm } = fields();
    await user.type(password, "Password123!");
    await user.type(confirm, "Password123!");
    await user.click(screen.getByRole("checkbox"));
    await user.click(screen.getByRole("button", { name: /./ }));

    await waitFor(() => { expect(router.state.location.pathname).toBe("/login"); });
    expect(router.state.location.search).toBe("?setup=done");
    const [url, init] = fetchSpy.mock.calls[0] as unknown as [string, RequestInit];
    expect(url).toBe("/api/v1/auth/staff-setup");
    expect(JSON.parse(init.body as string)).toMatchObject({
      token: "abc-123",
      password: "Password123!",
      acceptTerms: true,
      termsVersion: "2026-11",
    });
  });

  it("shows the generic server error in an alert and stays on the page", async () => {
    mockFetch(400, { title: "Invalid or expired setup code", detail: "Invalid or expired setup code" });
    const user = userEvent.setup();
    const router = renderAt("/setup?token=bad");

    const { password, confirm } = fields();
    await user.type(password, "Password123!");
    await user.type(confirm, "Password123!");
    await user.click(screen.getByRole("checkbox"));
    await user.click(screen.getByRole("button", { name: /./ }));

    expect(await screen.findByRole("alert")).toHaveTextContent("Invalid or expired setup code");
    expect(router.state.location.pathname).toBe("/setup");
  });
});
