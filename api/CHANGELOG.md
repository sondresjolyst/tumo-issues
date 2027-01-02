# Changelog

## [0.8.0](https://github.com/sondresjolyst/tumo-issues/compare/api-v0.7.4...api-v0.8.0) (2027-01-02)


### Features

* **api,app:** read issue panel owner writes and their queued answers ([#86](https://github.com/sondresjolyst/tumo-issues/issues/86)) ([4dcf211](https://github.com/sondresjolyst/tumo-issues/commit/4dcf2116cc8d737e2d773a5ff0ea2755cd673c75)), refs [#78](https://github.com/sondresjolyst/tumo-issues/issues/78)


### Bug Fixes

* **api:** keep newer pull request links and rebuild older ones in the catch-up sync ([#84](https://github.com/sondresjolyst/tumo-issues/issues/84)) ([8b00511](https://github.com/sondresjolyst/tumo-issues/commit/8b00511a02e04dbf08304357d76704b84665dfd2)), refs [#79](https://github.com/sondresjolyst/tumo-issues/issues/79)

## [0.7.4](https://github.com/sondresjolyst/tumo-issues/compare/api-v0.7.3...api-v0.7.4) (2027-01-02)


### Dependencies

* **nuget:** bump SjolystInnovation.AppKit.Hosting to 2.0.3 ([#82](https://github.com/sondresjolyst/tumo-issues/issues/82)) ([97f3aa9](https://github.com/sondresjolyst/tumo-issues/commit/97f3aa9946ec178443bfbc684bdec86f6713e8d3))

## [0.7.3](https://github.com/sondresjolyst/tumo-issues/compare/api-v0.7.2...api-v0.7.3) (2027-01-01)


### Bug Fixes

* **api:** run the startup seeds under an advisory lock ([#76](https://github.com/sondresjolyst/tumo-issues/issues/76)) ([79bb091](https://github.com/sondresjolyst/tumo-issues/commit/79bb09193a4f96cee07395e31de7ed085d5dfb7d))
* **api:** send owner writes from one instance at a time ([#75](https://github.com/sondresjolyst/tumo-issues/issues/75)) ([42a1ffb](https://github.com/sondresjolyst/tumo-issues/commit/42a1ffbe2b6ee7e510c487009d73061dfd3946dd))

## [0.7.2](https://github.com/sondresjolyst/tumo-issues/compare/api-v0.7.1...api-v0.7.2) (2027-01-01)


### Bug Fixes

* **api:** update appkit hosting to 2.0.2 ([#69](https://github.com/sondresjolyst/tumo-issues/issues/69)) ([284d8bf](https://github.com/sondresjolyst/tumo-issues/commit/284d8bf092099d7a3f277f3e627c3b9c888db033))


### Performance Improvements

* **api:** rebuild pull request links only when the link rules change ([#63](https://github.com/sondresjolyst/tumo-issues/issues/63)) ([7fd5263](https://github.com/sondresjolyst/tumo-issues/commit/7fd5263f590ba5f0592b509eab5b6ceafa6c4de2)), refs [#62](https://github.com/sondresjolyst/tumo-issues/issues/62)

## [0.7.1](https://github.com/sondresjolyst/tumo-issues/compare/api-v0.7.0...api-v0.7.1) (2026-12-28)


### Dependencies

* **docker:** update mcr.microsoft.com/dotnet/aspnet to 7307feb ([52e9a8a](https://github.com/sondresjolyst/tumo-issues/commit/52e9a8a1e6114959c9483c2311f6de78364401cb))
* **docker:** update mcr.microsoft.com/dotnet/sdk to d50f6bd ([52e9a8a](https://github.com/sondresjolyst/tumo-issues/commit/52e9a8a1e6114959c9483c2311f6de78364401cb))
* **docker:** update node from 26.11.1-slim to 26.15.1-slim ([52e9a8a](https://github.com/sondresjolyst/tumo-issues/commit/52e9a8a1e6114959c9483c2311f6de78364401cb))
* **nuget:** update Serilog.AspNetCore from 10.0.0 to 11.0.1 ([41a1086](https://github.com/sondresjolyst/tumo-issues/commit/41a1086d2e2d53d54b22c829e88230ee433e8ffc))

## [0.7.0](https://github.com/sondresjolyst/tumo-issues/compare/api-v0.6.0...api-v0.7.0) (2026-12-23)


### Features

* **app:** show the scopes of each mcp connection ([#42](https://github.com/sondresjolyst/tumo-issues/issues/42)) ([51e8665](https://github.com/sondresjolyst/tumo-issues/commit/51e86657b68015c196cd37bedd77b395c7b093c4)), refs [#39](https://github.com/sondresjolyst/tumo-issues/issues/39)

## [0.6.0](https://github.com/sondresjolyst/tumo-issues/compare/api-v0.5.0...api-v0.6.0) (2026-12-22)


### Features

* **app:** fold board columns down to their header ([#35](https://github.com/sondresjolyst/tumo-issues/issues/35)) ([2e4c44f](https://github.com/sondresjolyst/tumo-issues/commit/2e4c44fc6c32502d6e747bf0dea7d05dbeb3638d))
* **app:** show the github avatar and sort the repos table ([#34](https://github.com/sondresjolyst/tumo-issues/issues/34)) ([d2ad609](https://github.com/sondresjolyst/tumo-issues/commit/d2ad60923e95bfdf39c12153a090f5390e1e1da6))


### Bug Fixes

* **api:** tighten rule writes, the close rule and kept bulk runs ([#36](https://github.com/sondresjolyst/tumo-issues/issues/36)) ([5fde271](https://github.com/sondresjolyst/tumo-issues/commit/5fde271f37f4248776693cf7d73c917cce5de3b2))

## [0.5.0](https://github.com/sondresjolyst/tumo-issues/compare/api-v0.4.0...api-v0.5.0) (2026-12-22)


### Features

* **api:** add an mcp server for agents to work issues as the owner ([#28](https://github.com/sondresjolyst/tumo-issues/issues/28)) ([c29f5fc](https://github.com/sondresjolyst/tumo-issues/commit/c29f5fc64c9a1eacec73cc9e8f8196cbd0ff06d9))

## [0.4.0](https://github.com/sondresjolyst/tumo-issues/compare/api-v0.3.0...api-v0.4.0) (2026-12-22)


### Features

* add rules, the linked pull request close rule and background bulk actions ([#17](https://github.com/sondresjolyst/tumo-issues/issues/17)) ([54db404](https://github.com/sondresjolyst/tumo-issues/commit/54db404d64cb4d1db43a04b73e26cdad58c1e721))
* **inbox:** show the owner's new issues and hide triaged items ([#24](https://github.com/sondresjolyst/tumo-issues/issues/24)) ([7aadb7b](https://github.com/sondresjolyst/tumo-issues/commit/7aadb7bd69e7832defd52aa3fd07fd50898c9b8d))

## [0.3.0](https://github.com/sondresjolyst/tumo-issues/compare/api-v0.2.1...api-v0.3.0) (2026-12-21)


### Features

* add board, labels, issue lists, bulk actions and settings ([#10](https://github.com/sondresjolyst/tumo-issues/issues/10)) ([85e779b](https://github.com/sondresjolyst/tumo-issues/commit/85e779bf331ecdc999e50d3d1630f9fb2c2cb8d3))

## [0.2.1](https://github.com/sondresjolyst/tumo-issues/compare/api-v0.2.0...api-v0.2.1) (2026-12-21)


### Bug Fixes

* **api:** start a full sync when the github app is installed ([#5](https://github.com/sondresjolyst/tumo-issues/issues/5)) ([452a79f](https://github.com/sondresjolyst/tumo-issues/commit/452a79fede3919271c435e4b9de5d99c0f280a80))

## [0.2.0](https://github.com/sondresjolyst/tumo-issues/compare/api-v0.1.0...api-v0.2.0) (2026-12-21)


### Features

* add tumo issues foundation ([#2](https://github.com/sondresjolyst/tumo-issues/issues/2)) ([72a1b84](https://github.com/sondresjolyst/tumo-issues/commit/72a1b849bf91c76bcca041d6d92e206e2f4bad39))
