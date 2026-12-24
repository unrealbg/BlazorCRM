(function () {
  "use strict";
  const byId = (id) => document.getElementById(id);

  // ---- Theme ----
  function setTheme(isDark, persist) {
    if (persist) localStorage.setItem("theme", isDark ? "dark" : "light");
    const root = document.documentElement;
    root.classList.toggle("dark", isDark);
    root.style.colorScheme = isDark ? "dark" : "light";
  }

  function getThemePreference() {
    const saved = localStorage.getItem("theme");
    if (saved === "dark" || saved === "light") return saved;
    return matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light";
  }

  setTheme(getThemePreference() === "dark", false);
  matchMedia("(prefers-color-scheme: dark)").addEventListener("change", () =>
    setTheme(getThemePreference() === "dark", false),
  );

  // ---- Dialogs ----
  // Every dialog has data-dialog and a button with data-close. Listeners are on the document, because
  // Blazor replaces the prerendered elements when the page becomes interactive.
  const focusable = "a[href],button:not([disabled]),input:not([disabled]):not([type=hidden]),select:not([disabled]),textarea:not([disabled]),[tabindex='0']";
  const openDialog = () => [...document.querySelectorAll("[data-dialog]:not(.hidden)")].pop();
  let opener = null;

  function openModal(id) {
    const dialog = byId(id);
    if (!dialog) return;
    dialog.classList.remove("hidden");
    (dialog.querySelector("input,select,textarea") ?? dialog.querySelector(focusable))?.focus();
  }

  function closeModal(id) {
    byId(id)?.classList.add("hidden");
  }

  document.addEventListener("focusin", (e) => {
    if (!e.target.closest("[data-dialog]")) opener = e.target;
  });

  document.addEventListener("keydown", (e) => {
    if ((e.ctrlKey || e.metaKey) && !e.altKey && e.key.toLowerCase() === "k") {
      if (!byId("searchOverlay")) return;
      e.preventDefault();
      openSearch();
      return;
    }

    const dialog = openDialog();
    if (e.key === "Escape") {
      if (dialog) dialog.querySelector("button[data-close]")?.click();
      else closeMenus(null, true);
    } else if (e.key === "Tab" && dialog) {
      const items = [...dialog.querySelectorAll(focusable)].filter((el) => el.offsetParent !== null);
      if (!items.length) return;
      const first = items[0];
      const last = items[items.length - 1];
      const inside = items.includes(document.activeElement);
      if (e.shiftKey ? !inside || document.activeElement === first : !inside || document.activeElement === last) {
        e.preventDefault();
        (e.shiftKey ? last : first).focus();
      }
    }
  });

  // ---- Account menu ----
  function closeMenus(except, refocus) {
    document.querySelectorAll("details[data-menu][open]").forEach((menu) => {
      if (menu === except) return;
      menu.open = false;
      if (refocus) menu.querySelector("summary")?.focus();
    });
  }

  document.addEventListener("click", (e) => {
    closeMenus(e.target.closest(".menu-item") ? null : e.target.closest("details[data-menu]"), false);

    if (e.target.closest("[data-skip]")) {
      // With <base href="/"> a plain #main link would leave the page.
      e.preventDefault();
      byId("main")?.focus();
    } else if (e.target.closest("#openSearchOverlay")) {
      openSearch();
    } else if (e.target.closest("#searchOverlay [data-close], #searchOverlay a")) {
      closeModal("searchOverlay");
    }
  });

  // ---- Search ----
  let timer = null;
  let request = null;

  function openSearch() {
    openModal("searchOverlay");
    byId("searchOverlayInput")?.select();
  }

  function message(text) {
    const div = document.createElement("div");
    div.className = "search-note";
    div.textContent = text;
    return div;
  }

  // Names are user data: always set as text, never as HTML.
  function resultLink(item) {
    const link = document.createElement("a");
    link.className = "search-hit";
    link.href = item.url;
    const title = document.createElement("span");
    title.className = "strong";
    title.textContent = item.title;
    const subtitle = document.createElement("span");
    subtitle.className = "meta";
    subtitle.textContent = item.subtitle ?? "";
    link.append(title, subtitle);
    return link;
  }

  async function search(text) {
    const results = byId("searchOverlayResults");
    request?.abort();
    if (!results) return;
    if (text.length < 2) {
      results.replaceChildren();
      return;
    }

    const current = (request = new AbortController());
    try {
      const response = await fetch(`/api/search?q=${encodeURIComponent(text)}`, { signal: current.signal });
      if (!response.ok) {
        results.replaceChildren(message(response.status === 429 ? "Too many searches. Try again in a minute." : "Search is not available right now."));
        return;
      }

      const found = await response.json();
      const nodes = [];
      for (const [key, title] of [["companies", "Companies"], ["contacts", "Contacts"], ["deals", "Deals"]]) {
        if (!found[key]?.length) continue;
        const heading = document.createElement("div");
        heading.className = "search-group";
        heading.textContent = title;
        nodes.push(heading, ...found[key].map(resultLink));
      }
      results.replaceChildren(...(nodes.length ? nodes : [message(`Nothing found for "${text}"`)]));
    } catch (error) {
      if (error.name !== "AbortError") results.replaceChildren(message("Search is not available right now."));
    }
  }

  document.addEventListener("input", (e) => {
    if (e.target.id !== "searchOverlayInput") return;
    clearTimeout(timer);
    timer = setTimeout(() => search(e.target.value.trim()), 250);
  });

  document.addEventListener("keydown", (e) => {
    const overlay = e.target.closest?.("#searchOverlay");
    if (!overlay || !["ArrowDown", "ArrowUp", "Enter"].includes(e.key)) return;
    const input = byId("searchOverlayInput");
    const hits = [...overlay.querySelectorAll(".search-hit")];
    if (e.key === "Enter") {
      if (e.target === input) hits[0]?.click();
      return;
    }

    e.preventDefault();
    const next = hits.indexOf(document.activeElement) + (e.key === "ArrowDown" ? 1 : -1);
    if (next < 0) input.focus();
    else hits[Math.min(next, hits.length - 1)]?.focus();
  });

  // ---- Messages ----
  function showToast(text, kind) {
    const toast = document.createElement("div");
    toast.className = kind === "error" ? "toast toast-bad" : "toast";
    toast.textContent = text;
    byId("toasts")?.appendChild(toast);
    setTimeout(() => toast.remove(), kind === "error" ? 7000 : 3500);
  }

  // The message is shown by the page that loads next.
  function reloadWithToast(text) {
    sessionStorage.setItem("toast", text);
    location.reload();
  }

  Object.assign(window, { setTheme, getThemePreference, openModal, closeModal, showToast, reloadWithToast });

  // The public demo limits its open pages. A page that gets no connection still shows its content, but its buttons do nothing.
  new PerformanceObserver((list) => {
    if (list.getEntries().some((e) => e.responseStatus === 429 && e.name.includes("/_blazor/"))) {
      showToast("The demo is busy, so this page is not interactive. Please try again in a few minutes.", "error");
    }
  }).observe({ type: "resource", buffered: true });

  // Focus goes back to the control that opened a dialog.
  document.addEventListener("DOMContentLoaded", () => {
    const pending = sessionStorage.getItem("toast");
    if (pending) {
      sessionStorage.removeItem("toast");
      showToast(pending);
    }

    let wasOpen = false;
    new MutationObserver(() => {
      const isOpen = !!openDialog();
      if (wasOpen && !isOpen && opener?.isConnected && (document.activeElement === document.body || document.activeElement?.closest("[data-dialog]"))) {
        opener.focus();
      }
      wasOpen = isOpen;
      document.body.classList.toggle("dialog-open", isOpen);
    }).observe(document.body, { subtree: true, childList: true, attributes: true, attributeFilter: ["class"] });
  });
})();
