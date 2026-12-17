/* A small enhancement layer: screenshots and download links also work without JS. */
(() => {
  const tabs = [...document.querySelectorAll('[role="tab"]')];
  const selectTab = (selected, focus = false) => {
    tabs.forEach(tab => {
      const active = tab === selected;
      tab.setAttribute('aria-selected', String(active));
      tab.tabIndex = active ? 0 : -1;
      document.getElementById(tab.getAttribute('aria-controls')).hidden = !active;
    });
    if (focus) selected.focus();
  };
  tabs.forEach((tab, index) => {
    tab.addEventListener('click', () => selectTab(tab));
    tab.addEventListener('keydown', event => {
      let next;
      switch (event.key) {
        case 'ArrowLeft': next = (index - 1 + tabs.length) % tabs.length; break;
        case 'ArrowRight': next = (index + 1) % tabs.length; break;
        case 'Home': next = 0; break;
        case 'End': next = tabs.length - 1; break;
        default: return;
      }
      event.preventDefault();
      selectTab(tabs[next], true);
    });
  });
  if (tabs.length) {
    selectTab(tabs.find(tab => tab.getAttribute('aria-selected') === 'true') || tabs[0]);
    document.documentElement.classList.add('js');
  }

  const viewer = document.getElementById('viewer');
  if (!viewer || typeof viewer.showModal !== 'function') return;
  const image = viewer.querySelector('img');
  const scale = viewer.querySelector('[data-scale]');
  const canvas = viewer.querySelector('.viewer-canvas');
  const shots = tabs.map(tab => ({
    title: tab.textContent,
    img: document.getElementById(tab.getAttribute('aria-controls')).querySelector('.screenshot img')
  }));
  let current = 0;
  const showShot = index => {
    current = (index + shots.length) % shots.length;
    const {title, img} = shots[current];
    image.src = img.src;
    image.alt = img.alt;
    viewer.querySelector('#viewer-title').textContent = title;
    canvas.scrollTo(0, 0);
  };
  viewer.querySelector('[data-prev]').addEventListener('click', () => showShot(current - 1));
  viewer.querySelector('[data-next]').addEventListener('click', () => showShot(current + 1));
  viewer.addEventListener('keydown', event => {
    if (canvas.classList.contains('full-size') || event.altKey || event.ctrlKey || event.metaKey) return;
    if (event.key === 'ArrowLeft' || event.key === 'ArrowRight') {
      event.preventDefault();
      showShot(current + (event.key === 'ArrowLeft' ? -1 : 1));
    }
  });
  // Keep native scrolling for the full-size image and pinch gestures.
  let start;
  canvas.addEventListener('touchstart', event => {
    start = event.touches.length === 1 && !canvas.classList.contains('full-size')
      ? event.touches[0] : null;
  }, { passive: true });
  canvas.addEventListener('touchend', event => {
    if (!start) return;
    const end = event.changedTouches[0];
    const dx = end.clientX - start.clientX;
    const dy = end.clientY - start.clientY;
    start = null;
    if (Math.abs(dx) > Math.max(50, Math.abs(dy) * 2)) showShot(current + (dx < 0 ? 1 : -1));
  }, { passive: true });
  scale.addEventListener('click', () => {
    const fullSize = canvas.classList.toggle('full-size');
    scale.setAttribute('aria-pressed', String(fullSize));
    canvas.scrollTo(0, 0);
  });
  let trigger;
  document.querySelectorAll('[data-viewer]').forEach(link => {
    link.addEventListener('click', event => {
      if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
      const index = shots.findIndex(shot => shot.img.src === link.href);
      if (index < 0) return;
      event.preventDefault();
      trigger = link;
      showShot(index);
      canvas.classList.remove('full-size');
      scale.setAttribute('aria-pressed', 'false');
      viewer.showModal();
      document.body.classList.add('viewer-open');
    });
  });
  viewer.querySelector('[data-close]').addEventListener('click', () => viewer.close());
  viewer.addEventListener('click', event => {
    if (event.target !== viewer) return;
    const bounds = viewer.getBoundingClientRect();
    if (event.clientX < bounds.left || event.clientX > bounds.right || event.clientY < bounds.top || event.clientY > bounds.bottom) viewer.close();
  });
  viewer.addEventListener('close', () => {
    document.body.classList.remove('viewer-open');
    if (trigger?.isConnected) trigger.focus({ preventScroll: true });
  });
})();
