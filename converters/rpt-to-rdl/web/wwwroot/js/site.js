(function () {
    'use strict';

    var form = document.getElementById('convertForm');
    var filesInput = document.getElementById('reportFiles');
    var folderInput = document.getElementById('reportFolder');
    var button = document.getElementById('convertButton');
    var formMessage = document.getElementById('formMessage');
    var jobArea = document.getElementById('jobArea');
    var jobState = document.getElementById('jobState');
    var jobSpinner = document.getElementById('jobSpinner');
    var jobMessage = document.getElementById('jobMessage');
    var jobOutput = document.getElementById('jobOutput');
    var jobResult = document.getElementById('jobResult');
    var jobFiles = document.getElementById('jobFiles');
    var downloadLink = document.getElementById('downloadLink');
    var summaryLink = document.getElementById('summaryLink');

    var badges = {
        Queued: 'bg-secondary',
        Running: 'bg-primary',
        Finished: 'bg-success',
        Failed: 'bg-danger'
    };

    function isReport(name) {
        return /\.rpt$/i.test(name);
    }

    function collect() {
        var data = new FormData();
        var count = 0;
        Array.prototype.forEach.call(filesInput.files, function (file) {
            if (isReport(file.name)) {
                data.append('files', file, file.name);
                count++;
            }
        });
        Array.prototype.forEach.call(folderInput.files, function (file) {
            if (isReport(file.name)) {
                data.append('files', file, file.webkitRelativePath || file.name);
                count++;
            }
        });
        return { data: data, count: count };
    }

    function showState(state) {
        jobState.textContent = state;
        jobState.className = 'badge ' + (badges[state] || 'bg-secondary');
        jobSpinner.hidden = state !== 'Running';
    }

    function showJob(job) {
        showState(job.state);
        jobMessage.textContent = job.message || '';
        jobOutput.textContent = (job.lines || []).join('\n');
        jobOutput.scrollTop = jobOutput.scrollHeight;
        var ended = job.state === 'Finished' || job.state === 'Failed';
        if (ended) {
            jobFiles.replaceChildren();
            (job.files || []).forEach(function (name) {
                var item = document.createElement('li');
                item.textContent = name;
                jobFiles.appendChild(item);
            });
            var id = encodeURIComponent(job.id);
            downloadLink.href = '/jobs/' + id + '/download';
            summaryLink.href = '/jobs/' + id + '/summary';
            var hasSummary = (job.files || []).some(function (name) { return name.toLowerCase() === 'summary.html'; });
            summaryLink.hidden = !hasSummary;
            downloadLink.hidden = (job.files || []).length === 0;
            jobResult.hidden = false;
        }
        return ended;
    }

    function poll(id) {
        fetch('/jobs/' + encodeURIComponent(id), { headers: { 'Accept': 'application/json' } })
            .then(function (response) {
                if (!response.ok) {
                    throw new Error('The job could not be read (HTTP ' + response.status + ').');
                }
                return response.json();
            })
            .then(function (job) {
                if (showJob(job)) {
                    button.disabled = false;
                } else {
                    window.setTimeout(function () { poll(id); }, 1000);
                }
            })
            .catch(function (error) {
                showState('Failed');
                jobMessage.textContent = error.message;
                button.disabled = false;
            });
    }

    form.addEventListener('submit', function (event) {
        event.preventDefault();
        formMessage.textContent = '';
        var chosen = collect();
        if (chosen.count === 0) {
            formMessage.textContent = 'Choose at least one .rpt file, or a folder that holds .rpt files.';
            return;
        }

        var token = form.querySelector('input[name="__RequestVerificationToken"]');
        if (token) {
            chosen.data.append('__RequestVerificationToken', token.value);
        }

        button.disabled = true;
        jobArea.hidden = false;
        jobResult.hidden = true;
        jobOutput.textContent = '';
        jobMessage.textContent = 'Uploading ' + chosen.count + ' report(s)...';
        showState('Queued');

        fetch('/convert', { method: 'POST', body: chosen.data })
            .then(function (response) {
                return response.json().catch(function () { return {}; }).then(function (body) {
                    if (!response.ok) {
                        throw new Error(body.error || ('The upload was rejected (HTTP ' + response.status + ').'));
                    }
                    return body;
                });
            })
            .then(function (body) {
                jobMessage.textContent = '';
                poll(body.id);
            })
            .catch(function (error) {
                jobArea.hidden = true;
                formMessage.textContent = error.message;
                button.disabled = false;
            });
    });
}());
