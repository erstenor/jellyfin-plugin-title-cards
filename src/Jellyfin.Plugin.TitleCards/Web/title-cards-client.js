// Title Cards: adds the title card choices to Settings > Display in the web client: whether to show
// title cards, their style (a gallery of examples), whether they carry the library name, and whether
// covers are cropped to fill. Choices are saved on the server, so they apply in every app the user
// signs in to. Works with the React Display page (Jellyfin 12.2) and the older template-based one.
(function () {
    'use strict';

    var CHECKED_ICON = 'M19 3H5c-1.11 0-2 .9-2 2v14c0 1.1.89 2 2 2h14c1.11 0 2-.9 2-2V5c0-1.1-.89-2-2-2zm-9 14l-5-5 1.41-1.41L10 14.17l7.59-7.59L19 8l-9 9z';
    var UNCHECKED_ICON = 'M19 5v14H5V5h14m0-2H5c-1.1 0-2 .9-2 2v14c0 1.1.9 2 2 2h14c1.1 0 2-.9 2-2V5c0-1.1-.9-2-2-2z';

    var CSS = ''
        + '.titleCardsStyles { margin: 1.25em 0 1.5em; }'
        + '.titleCardsStyles.disabled { opacity: 0.5; pointer-events: none; }'
        + '.titleCardsStylesLabel { margin-bottom: 0.5em; }'
        + '.titleCardsStylesGrid { display: grid; grid-template-columns: repeat(auto-fill, minmax(10.5em, 1fr)); gap: 0.75em; }'
        + '.titleCardsStyle { box-sizing: border-box; display: flex; flex-direction: column; gap: 0.4em; margin: 0; padding: 0.35em;'
        + ' font: inherit; color: inherit; text-align: center; cursor: pointer; background: rgba(128, 128, 128, 0.12);'
        + ' border: 2px solid transparent; border-radius: 0.4em; }'
        + '.titleCardsStyle:hover { background: rgba(128, 128, 128, 0.22); }'
        + '.titleCardsStyle:focus-visible { outline: 2px solid var(--theme-primary-color, #00a4dc); outline-offset: 2px; }'
        + '.titleCardsStyle[aria-checked="true"] { border-color: var(--theme-primary-color, #00a4dc); background: rgba(0, 164, 220, 0.15); }'
        + '.titleCardsStyle img { display: block; width: 100%; aspect-ratio: 16 / 9; object-fit: cover; border-radius: 0.25em; background: #111; }'
        + '.titleCardsStyle span { font-size: 0.9em; }'
        + '.titleCardsStylesHelp { margin-top: 0.6em; }';

    var CHECKBOXES = {
        show: {
            field: 'titleCardsShow',
            key: 'ShowTitleCards',
            label: 'Show title cards',
            describe: function (p) {
                return 'Library images on the home screen are collages of each library\'s artwork. Turn off to see '
                    + 'Jellyfin\'s own library images. Saved straight away and applies in all your apps, including TV '
                    + 'apps, the next time their home screen loads.'
                    + (p.IsDefault ? '' : ' Server default: ' + (p.ServerDefault ? 'on' : 'off') + '.');
            }
        },
        title: {
            field: 'titleCardsTitle',
            key: 'ShowTitle',
            label: 'Show library names on title cards',
            describe: function (p) {
                return 'Draws the library name across the middle of each card, as Jellyfin does. Off: the artwork '
                    + 'alone, with lettering in posters left as it is; most apps also show the name under the card.'
                    + (p.TitleIsDefault ? '' : ' Server default: ' + (p.ServerShowTitle ? 'on' : 'off') + '.');
            },
            enabled: function (p) { return !!p.ShowTitleCards; }
        },
        crop: {
            field: 'titleCardsCrop',
            key: 'CropToFill',
            label: 'Crop covers to fill their tiles',
            describe: function (p) {
                return 'Album, book and audiobook covers fill their tiles edge to edge, losing their top and bottom. '
                    + 'Off: each cover is shown whole on a blurred copy of itself.'
                    + (p.CropIsDefault ? '' : ' Server default: ' + (p.ServerCropDefault ? 'on' : 'off') + '.');
            },
            enabled: function (p) { return !!p.ShowTitleCards; }
        }
    };

    function isDisplaySettings() {
        return /mypreferencesdisplay/i.test(window.location.hash || window.location.pathname);
    }

    function editingAnotherUser() {
        var match = /[?&]userId=([0-9a-f-]+)/i.exec(window.location.hash || window.location.search);
        return match && window.ApiClient && match[1].replace(/-/g, '').toLowerCase()
            !== String(window.ApiClient.getCurrentUserId()).replace(/-/g, '').toLowerCase();
    }

    function request(method, path, body) {
        return window.ApiClient.ajax({
            type: method,
            url: window.ApiClient.getUrl(path),
            dataType: 'json',
            contentType: 'application/json',
            data: body ? JSON.stringify(body) : undefined
        });
    }

    function addCss() {
        if (!document.getElementById('titleCardsCss')) {
            var style = document.createElement('style');
            style.id = 'titleCardsCss';
            style.textContent = CSS;
            document.head.appendChild(style);
        }
    }

    // Copies the page's own "blurred placeholders" row, so the settings look like their neighbours.
    function buildFromReactRow(row, setting) {
        var copy = row.cloneNode(true);
        copy.classList.add('titleCardsSetting');
        var input = copy.querySelector('input');
        input.name = setting.field;
        input.id = setting.field;
        input.removeAttribute('checked');
        var help = copy.querySelector('.MuiFormHelperText-root, p');
        if (help) {
            help.id = setting.field + '-description';
        }

        var label = copy.querySelector('label');
        if (label) {
            label.setAttribute('aria-describedby', setting.field + '-description');
        }

        var text = copy.querySelector('.MuiFormControlLabel-label');
        if (text) {
            text.textContent = setting.label;
        }

        var box = input.parentNode;
        var path = copy.querySelector('svg path');
        return {
            element: copy,
            input: input,
            help: help,
            render: function () {
                box.classList.toggle('Mui-checked', input.checked);
                box.classList.toggle('Mui-disabled', input.disabled);
                copy.style.opacity = input.disabled ? '0.6' : '';
                if (path) {
                    path.setAttribute('d', input.checked ? CHECKED_ICON : UNCHECKED_ICON);
                }
            }
        };
    }

    function buildLegacy(setting) {
        var element = document.createElement('div');
        element.className = 'checkboxContainer checkboxContainer-withDescription titleCardsSetting';
        element.innerHTML = '<label><input type="checkbox" is="emby-checkbox" id="' + setting.field + '" />'
            + '<span></span></label>'
            + '<div class="fieldDescription checkboxFieldDescription"></div>';
        element.querySelector('span').textContent = setting.label;
        return {
            element: element,
            input: element.querySelector('input'),
            help: element.querySelector('.fieldDescription'),
            render: function () {}
        };
    }

    // A checkbox row that saves its own field when changed.
    function checkboxRow(build, setting, save) {
        var row = build(setting);
        row.input.addEventListener('change', function (event) {
            // The page's own form must not see these fields.
            event.stopPropagation();
            var change = {};
            change[setting.key] = row.input.checked;
            save(change);
        });
        row.show = function (p) {
            row.input.checked = !!p[setting.key];
            row.input.disabled = setting.enabled ? !setting.enabled(p) : false;
            if (row.help) {
                row.help.textContent = setting.describe(p);
            }

            row.render();
        };
        row.busy = function () {
            row.input.disabled = true;
            row.render();
        };
        return row;
    }

    // The style gallery: one example card per style, showing the choice with or without the library name.
    function galleryRow(styles, save) {
        var element = document.createElement('div');
        element.className = 'titleCardsSetting titleCardsStyles';
        element.innerHTML = '<div class="titleCardsStylesLabel" id="titleCardsStyleLabel">Title card style</div>'
            + '<div class="titleCardsStylesGrid" role="radiogroup" aria-labelledby="titleCardsStyleLabel"></div>'
            + '<div class="fieldDescription titleCardsStylesHelp"></div>';
        var grid = element.querySelector('.titleCardsStylesGrid');
        var help = element.querySelector('.titleCardsStylesHelp');
        var buttons = styles.map(function (style) {
            var button = document.createElement('button');
            button.type = 'button';
            button.className = 'titleCardsStyle';
            button.setAttribute('role', 'radio');
            button.setAttribute('data-key', style.Key);
            button.setAttribute('aria-label', style.Label);
            button.title = style.Description;
            var image = document.createElement('img');
            image.alt = '';
            image.loading = 'lazy';
            var name = document.createElement('span');
            name.textContent = style.Label;
            button.appendChild(image);
            button.appendChild(name);
            button.addEventListener('click', function (event) {
                event.preventDefault();
                event.stopPropagation();
                if (button.getAttribute('aria-checked') !== 'true') {
                    save({ Style: style.Key });
                }
            });
            // Arrow keys move between styles, as in other radio groups.
            button.addEventListener('keydown', function (event) {
                var step = { ArrowRight: 1, ArrowDown: 1, ArrowLeft: -1, ArrowUp: -1 }[event.key];
                if (step) {
                    event.preventDefault();
                    var index = (buttons.indexOf(button) + step + buttons.length) % buttons.length;
                    buttons[index].focus();
                }
            });
            grid.appendChild(button);
            return button;
        });

        return {
            element: element,
            show: function (p) {
                var selected = styles.filter(function (style) { return style.Key === p.Style; })[0] || styles[0];
                buttons.forEach(function (button) {
                    var key = button.getAttribute('data-key');
                    var checked = key === selected.Key;
                    button.setAttribute('aria-checked', checked ? 'true' : 'false');
                    button.tabIndex = checked ? 0 : -1;
                    button.disabled = !p.ShowTitleCards;
                    button.querySelector('img').src = window.ApiClient.getUrl('TitleCards/Examples/' + key + (p.ShowTitle ? '' : '-plain') + '.jpg');
                });
                element.classList.toggle('disabled', !p.ShowTitleCards);
                var server = styles.filter(function (style) { return style.Key === p.ServerStyle; })[0];
                help.textContent = selected.Description
                    + ' Examples show public domain artwork; your cards use your libraries\' own. A newly chosen style'
                    + ' is ready within a minute or so; until then your cards keep their current look.'
                    + (p.StyleIsDefault || !server ? '' : ' Server default: ' + server.Label + '.');
            },
            busy: function () {
                buttons.forEach(function (button) { button.disabled = true; });
            }
        };
    }

    function attach(build, anchor) {
        addCss();
        return Promise.all([request('GET', 'TitleCards/Preference'), request('GET', 'TitleCards/Styles')]).then(function (results) {
            var rows = [];
            var current = results[0];

            function show(preference) {
                current = preference;
                rows.forEach(function (row) { row.show(preference); });
            }

            function save(change) {
                rows.forEach(function (row) { row.busy(); });
                request('POST', 'TitleCards/Preference', change).then(show, function () {
                    show(current);
                });
            }

            rows = [
                checkboxRow(build, CHECKBOXES.show, save),
                galleryRow(results[1], save),
                checkboxRow(build, CHECKBOXES.title, save),
                checkboxRow(build, CHECKBOXES.crop, save)
            ];
            // The page may have been re-rendered while waiting; only add the rows once.
            if (document.getElementById(CHECKBOXES.show.field) || !anchor.isConnected) {
                return;
            }

            rows.reduce(function (previous, row) {
                previous.parentNode.insertBefore(row.element, previous.nextSibling);
                return row.element;
            }, anchor);
            show(current);
        }, function () {
            // Without the plugin's API (an older server, or no permission) the page stays as it is.
        });
    }

    var attaching = false;

    function check() {
        if (attaching || !isDisplaySettings() || !window.ApiClient || editingAnotherUser() || document.getElementById(CHECKBOXES.show.field)) {
            return;
        }

        var reactField = document.querySelector('input[name="enableBlurHash"]');
        var reactRow = reactField && reactField.closest('.MuiFormControl-root');
        var legacyField = !reactRow && document.querySelector('#chkBlurhash, #chkFadein');
        var legacyRow = legacyField && legacyField.closest('.checkboxContainer');
        if (!reactRow && !legacyRow) {
            return;
        }

        // attach() waits for the server; don't start a second one meanwhile.
        attaching = true;
        var attached = reactRow
            ? attach(function (setting) { return buildFromReactRow(reactRow, setting); }, reactRow)
            : attach(buildLegacy, legacyRow);
        attached.then(function () { attaching = false; });
    }

    var pending = false;
    new MutationObserver(function () {
        if (!pending) {
            pending = true;
            window.requestAnimationFrame(function () {
                pending = false;
                check();
            });
        }
    }).observe(document.documentElement, { childList: true, subtree: true });
    check();
}());
