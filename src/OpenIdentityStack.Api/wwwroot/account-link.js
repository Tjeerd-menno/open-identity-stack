(() => {
    const code = window.location.hash.slice(1);
    if (!/^[A-Za-z0-9_-]{1,1024}$/.test(code)) return;
    document.getElementById("code").value = code;
    document.getElementById("code-entry").hidden = true;
    window.history.replaceState(null, "", window.location.pathname);
})();
