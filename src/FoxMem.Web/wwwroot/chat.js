const views = new WeakMap();

function watch(container) {
    let view = views.get(container);
    if (!view) {
        view = { following: true, top: container.scrollTop };
        views.set(container, view);
        container.addEventListener("scroll", () => track(container, view), { passive: true });
    }
    return view;
}

// Any upward scroll stops following, however small. Scrolling back down to the end resumes it.
// New text also increases the distance from the end, so distance alone cannot show that the user moved.
function track(container, view) {
    const top = container.scrollTop;
    const distance = container.scrollHeight - top - container.clientHeight;
    if (top < view.top) view.following = distance <= 2;
    else if (top > view.top && distance < 40) view.following = true;
    view.top = top;
}

export function scrollChat(container, force) {
    if (!container) return;
    const view = watch(container);
    // The scroll event can arrive after this call, so check for movement here too.
    track(container, view);
    if (force) view.following = true;
    if (!view.following) return;
    container.scrollTop = container.scrollHeight;
    view.top = container.scrollTop;
}

// Blazor handles the send. This only stops the browser adding a new line first.
// The element can also be a parent of text boxes that come and go. Enter must still work on its buttons and links.
export function suppressEnter(element) {
    element?.addEventListener("keydown", event => {
        if (event.target.tagName !== "TEXTAREA") return;
        if (event.key === "Enter" && !event.shiftKey && !event.isComposing) event.preventDefault();
    });
}
