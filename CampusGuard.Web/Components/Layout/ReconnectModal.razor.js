function init() {
    const reconnectModal = document.getElementById("components-reconnect-modal");
    if (!reconnectModal) {
        // Retry after a small delay to allow Blazor to render the dialog DOM
        setTimeout(init, 100);
        return;
    }

    // Bind event listeners safely once elements exist
    reconnectModal.addEventListener("components-reconnect-state-changed", handleReconnectStateChanged);

    const retryButton = document.getElementById("components-reconnect-button");
    if (retryButton) {
        retryButton.addEventListener("click", retry);
    }

    const resumeButton = document.getElementById("components-resume-button");
    if (resumeButton) {
        resumeButton.addEventListener("click", resume);
    }

    // UI-PLAN P0: "Reload the page", shown when reconnecting or resuming has failed.
    const reloadButton = document.getElementById("components-reload-button");
    if (reloadButton) {
        reloadButton.addEventListener("click", () => location.reload());
    }
}

function handleReconnectStateChanged(event) {
    const reconnectModal = document.getElementById("components-reconnect-modal");
    if (!reconnectModal) return;

    if (event.detail.state === "show") {
        reconnectModal.showModal();
    } else if (event.detail.state === "hide") {
        reconnectModal.close();
    } else if (event.detail.state === "failed") {
        document.addEventListener("visibilitychange", retryWhenDocumentBecomesVisible);
    } else if (event.detail.state === "rejected") {
        location.reload();
    }
}

async function retry() {
    document.removeEventListener("visibilitychange", retryWhenDocumentBecomesVisible);

    try {
        const successful = await Blazor.reconnect();
        if (!successful) {
            const resumeSuccessful = await Blazor.resumeCircuit();
            if (!resumeSuccessful) {
                location.reload();
            } else {
                const reconnectModal = document.getElementById("components-reconnect-modal");
                if (reconnectModal) reconnectModal.close();
            }
        }
    } catch (err) {
        document.addEventListener("visibilitychange", retryWhenDocumentBecomesVisible);
    }
}

async function resume() {
    try {
        const successful = await Blazor.resumeCircuit();
        if (!successful) {
            location.reload();
        }
    } catch {
        const reconnectModal = document.getElementById("components-reconnect-modal");
        if (reconnectModal) {
            reconnectModal.classList.replace("components-reconnect-paused", "components-reconnect-resume-failed");
        }
    }
}

async function retryWhenDocumentBecomesVisible() {
    if (document.visibilityState === "visible") {
        await retry();
    }
}

// Start initialization
init();
