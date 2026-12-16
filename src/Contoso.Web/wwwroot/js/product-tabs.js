(() => {
    document.querySelectorAll("[data-product-tabs]").forEach(container => {
        const tabList = container.querySelector("[data-product-tab-list]");
        if (!tabList) return;

        const tabs = Array.from(tabList.querySelectorAll("button[aria-controls]"));
        const panels = tabs.map(tab => document.getElementById(tab.getAttribute("aria-controls")));
        if (tabs.length !== 2 || panels.some(panel => !panel || !container.contains(panel))) return;

        const select = index => {
            tabs.forEach((tab, position) => {
                const selected = position === index;
                tab.setAttribute("aria-selected", String(selected));
                tab.tabIndex = selected ? 0 : -1;
                panels[position].hidden = !selected;
            });
        };

        tabs.forEach((tab, index) => {
            tab.addEventListener("click", () => select(index));
            tab.addEventListener("keydown", event => {
                let next;
                switch (event.key) {
                    case "ArrowRight": next = (index + 1) % tabs.length; break;
                    case "ArrowLeft": next = (index + tabs.length - 1) % tabs.length; break;
                    case "Home": next = 0; break;
                    case "End": next = tabs.length - 1; break;
                    default: return;
                }
                event.preventDefault();
                select(next);
                tabs[next].focus();
            });
            tab.setAttribute("role", "tab");
            panels[index].setAttribute("role", "tabpanel");
            panels[index].setAttribute("aria-labelledby", tab.id);
            panels[index].tabIndex = 0;
        });

        tabList.setAttribute("role", "tablist");
        tabList.setAttribute("aria-label", "Product details");
        select(0);
        container.setAttribute("data-enhanced", "");
        tabList.hidden = false;
    });
})();
