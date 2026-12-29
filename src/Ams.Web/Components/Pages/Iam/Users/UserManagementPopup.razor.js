const registered = new WeakSet();
export function show(dialog) {
    if (!dialog.isConnected || dialog.open) return;
    if (!registered.has(dialog)) {
        dialog.addEventListener("cancel", event => event.preventDefault());
        registered.add(dialog);
    }
    dialog.showModal();
}
export function close(dialog) {
    if (dialog.open) dialog.close();
}
export function download(name, content) {
    const url = URL.createObjectURL(new Blob(["\ufeff", content], { type: "text/csv;charset=utf-8" }));
    const link = document.createElement("a");
    link.href = url;
    link.download = name;
    document.body.appendChild(link);
    link.click();
    link.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
}
