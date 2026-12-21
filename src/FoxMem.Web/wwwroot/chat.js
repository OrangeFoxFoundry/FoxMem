export function scrollChat(container, force) {
    if (!container) return;
    const distance = container.scrollHeight - container.scrollTop - container.clientHeight;
    if (force || distance < 180) container.scrollTop = container.scrollHeight;
}
