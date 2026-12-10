#region FileHeader

// /****************************** Module Header ******************************\
// Module Name:  EgrantsAccessController.cs
// Solution: egrants_new
// Project:  egrants
// Created: 2025-12-01
// Contributors:
//      - Feroz, Aalyaan (NIH/NCI) [C] - feroza2
//      -
// Copyright (c) National Institute of Health
// 
// <Description of the file>
// 
// This source is subject to the NIH Softwre License.
// See https://ncihub.org/resources/899/download/Guidelines_for_Releasing_Research_Software_04062015.pdf
// All other rights reserved.
// 
// THE SOFTWARE IS PROVIDED "AS IS" AND ANY EXPRESS OR IMPLIED
// WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF
// MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
// NONINFRINGEMENT ARE DISCLAIMED. IN NO EVENT SHALL THE NATIONAL
// CANCER INSTITUTE (THE PROVIDER), THE NATIONAL INSTITUTES OF HEALTH, THE
// U.S. GOVERNMENT OR THE INDIVIDUAL DEVELOPERS BE LIABLE FOR ANY DIRECT,
// INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
// (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
// SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION)
// HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT,
// STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN
// ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE
// POSSIBILITY OF SUCH DAMAGE.
// \***************************************************************************/

#endregion

#region

using System;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

using eGrants.Models;
using eGrants.Common;
using eGrants.Repositories.Interfaces;
using eGrants.Services.Interfaces;
using System.Xml.Serialization;
using Serilog;

#endregion

namespace eGrants.Controllers.Admin
{
    /// <summary>
    ///     The egrants access controller.
    /// </summary>
    public class EgrantsAccessController : Controller
    {
        private readonly ICommonRepository _commonRepository;
        private readonly ICommonService _commonService;
        private readonly ISessionInfoService _sessionInfoService;
        private readonly IEgrantsAccessService _egrantsAccessService;
        private readonly IWebHostEnvironment _environment;
        private readonly EgrantsCommon _egrantsCommon;

        private const string ImpersonationUserIdSessionKey = "ImpersonationUserId";
        private const string ImpersonationIcSessionKey = "ImpersonationIc";
        private const string ImpersonationActorUserIdSessionKey = "ImpersonationActorUserId";

        public EgrantsAccessController(ICommonService commonService, ICommonRepository commonRepository, 
            ISessionInfoService sessionInfoService, IEgrantsAccessService egrantsAccessService, IWebHostEnvironment environment, EgrantsCommon egrantsCommon)
        {
            _commonRepository = commonRepository;
            _commonService = commonService;
            _sessionInfoService = sessionInfoService;
            _egrantsAccessService = egrantsAccessService;
            _environment = environment;
            _egrantsCommon = egrantsCommon;
        }

        /// <summary>
        /// The index.
        /// </summary>
        /// <param name="index_id">The index_id.</param>
        /// <param name="active_id">The active_id.</param>
        /// <param name="page">The page number for pagination.</param>
        /// <param name="sortColumn">The column to sort by (optional).</param>
        /// <param name="sortDirection">The sort direction: "asc" or "desc" (optional).</param>
        /// <returns>The <see cref="ActionResult"/>.</returns>
        public ActionResult Index(
            int index_id = 0,
            int active_id = 1,
            int page = 1,
            string sortColumn = "person_name",
            string sortDirection = "asc")
        {
            var sessionInfo = _sessionInfoService.GetSessionInfo(HttpContext.Session);

            // save info
            ViewBag.IndexID = index_id;
            ViewBag.ActiveID = active_id;
            ViewBag.CurrentPage = page;

            // For sorting visual in the View
            ViewBag.SortColumn = sortColumn;
            ViewBag.SortDirection = sortDirection;

            // load admin menu list
            ViewBag.AdminMenu = _commonRepository.LoadAdminMenus(sessionInfo.UserId);

            // load Character Index
            ViewBag.CharacterIndex = _commonService.LoadCharacterIndex();

            // load user list
            var users = _egrantsAccessService.LoadUsers(
                "load",
                index_id,
                active_id,
                0,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                0,
                0,
                1,
                0,
                0,
                0,
                0,
                0,
                0,
                0,
                0,
                string.Empty,
                sessionInfo.Ic,
                sessionInfo.UserId);

            // In-memory sorting
            users = SortUsers(users, sortColumn, sortDirection);

            ViewBag.LoadUsers = users;

            return View("~/Views/Admin/EgrantsAccessIndex.cshtml");
        }

        // Sorting helper method
        private List<EgrantsUsers> SortUsers(IEnumerable<EgrantsUsers> users, string sortColumn, string sortDirection)
        {
            Func<EgrantsUsers, object> keySelector = sortColumn?.ToLower() switch
            {
                "userid" => u => u.userid,
                "position_name" => u => u.position_name,
                "can_egrants" => u => u.can_egrants,
                "can_mgt" => u => u.can_mgt,
                "can_admin" => u => u.can_admin,
                "can_dashboard" => u => u.can_dashboard,
                "can_iccoord" => u => u.can_iccoord,
                "start_date" => u => u.start_date,
                "end_date" => u => u.end_date,
                _ => u => u.person_name
            };

            return sortDirection == "desc"
                ? users.OrderByDescending(keySelector).ToList()
                : users.OrderBy(keySelector).ToList();
        }

        // load all appls list with or without documents
        /// <summary>
        /// The to_ check_ userid.
        /// </summary>
        /// <param name="userid">
        /// The userid.
        /// </param>
        /// <returns>
        /// The <see cref="int"/> .
        /// </returns>
        public int To_Check_Userid(string userid)
        {
            var count_userid = _egrantsAccessService.ToCheckUserid(userid);

            return count_userid;
        }

        /// <summary>
        /// The to_ search.
        /// </summary>
        /// <param name="person_id">
        /// The person_id.
        /// </param>
        /// <returns>
        /// The <see cref="ActionResult"/> .
        /// </returns>
        public ActionResult To_Search(int person_id)
        {
            var sessionInfo = _sessionInfoService.GetSessionInfo(HttpContext.Session);
            // load admin menu list
            ViewBag.AdminMenu = _commonRepository.LoadAdminMenus(sessionInfo.UserId);

            // load profiles
            ViewBag.Profiles = _commonService.LoadProfiles();

            // load positions
            ViewBag.Positions = _commonService.LoadPositions();

            // Load Coordinators
            ViewBag.Coordinators = _commonService.LoadCoordinators();
            ViewBag.EnableImpersonation = IsImpersonationAllowed();

            // load user data 
            ViewBag.User = _egrantsAccessService.LoadUsers(
                "search",
                0,
                0,
                person_id,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                0,
                0,
                1,
                0,
                0,
                0,
                0,
                0,
                0,
                0,
                0,
                string.Empty,
                sessionInfo.Ic,
                sessionInfo.UserId);

            return View("~/Views/Admin/EgrantsAccessUpdate.cshtml");
        }

        /// <summary>
        ///     The to_ add.
        /// </summary>
        /// <returns>
        ///     The <see cref="ActionResult" /> .
        /// </returns>
        [HttpGet]
        public ActionResult To_Add()
        {
            var sessionInfo = _sessionInfoService.GetSessionInfo(HttpContext.Session);
            // load admin menu list
            ViewBag.AdminMenu = _commonRepository.LoadAdminMenus(sessionInfo.UserId);

            // load profiles
            ViewBag.Profiles = _commonService.LoadProfiles();

            // load positions
            ViewBag.Positions = _commonService.LoadPositions();

            // Load Coordinators
            ViewBag.Coordinators = _commonService.LoadCoordinators();
            ViewBag.EnableImpersonation = IsImpersonationAllowed();

            // Load user data
            ViewBag.User = null;

            return View("~/Views/Admin/EgrantsAccessCreate.cshtml");
        }

        /// <summary>
        /// The to_ update.
        /// </summary>
        /// <param name="act">
        /// The act.
        /// </param>
        /// <param name="user_id">
        /// The user_id.
        /// </param>
        /// <param name="login_id">
        /// The login_id.
        /// </param>
        /// <param name="first_name">
        /// The first_name.
        /// </param>
        /// <param name="last_name">
        /// The last_name.
        /// </param>
        /// <param name="middle_name">
        /// The middle_name.
        /// </param>
        /// <param name="email_address">
        /// The email_address.
        /// </param>
        /// <param name="phone_num">
        /// The phone_num.
        /// </param>
        /// <param name="egrants_tab">
        /// The egrants_tab.
        /// </param>
        /// <param name="mgt_tab">
        /// The mgt_tab.
        /// </param>
        /// <param name="admin_tab">
        /// The admin_tab.
        /// </param>
        /// <param name="docman_tab">
        /// The docman_tab.
        /// </param>
        /// <param name="cft_tab">
        /// The cft_tab.
        /// </param>
        /// <param name="dashboard_tab">
        /// The dashboard_tab.
        /// </param>
        /// <param name="iccoord_tab">
        /// The iccoord_tab.
        /// </param>
        /// <param name="ic_id">
        /// The ic_id.
        /// </param>
        /// <param name="position_id">
        /// The position_id.
        /// </param>
        /// <param name="coordinator_id">
        /// The coordinator_id.
        /// </param>
        /// <param name="is_coordinator">
        /// The is_coordinator.
        /// </param>
        /// <param name="end_date">
        /// The end_date.
        /// </param>
        /// <returns>
        /// The <see cref="ActionResult"/> .
        /// </returns>
        public ActionResult To_Update(
            string act,
            int user_id = 0,
            string login_id = "",
            string first_name = "",
            string last_name = "",
            string middle_name = "",
            string email_address = "",
            string phone_num = "",
            int egrants_tab = 0,
            int mgt_tab = 0,
            int admin_tab = 0,
            int docman_tab = 0,
            int cft_tab = 0,
            int dashboard_tab = 0,
            int iccoord_tab = 0,
            int ic_id = 0,
            int position_id = 0,
            int coordinator_id = 0,
            int is_coordinator = 0,
            string end_date = "",
            bool applyImpersonationAfterUpdate = false,
            bool enableImpersonation = false,
            string impersonationUserId = "",
            string impersonationIc = "")
        {
            var sessionInfo = _sessionInfoService.GetSessionInfo(HttpContext.Session);
            // load admin menu list
            ViewBag.AdminMenu = _commonRepository.LoadAdminMenus(sessionInfo.UserId);

            // run db and update user data --commented by Leon 6/4/2019                     
            // EgrantsAccess.run_db(act, 0, 0, user_id, login_id, last_name, first_name, middle_name, email_address, phone_num, coordinator_id, position_id, ic_id, egrants_tab, mgt_tab, admin_tab, docman_tab, cft_tab, dashboard_tab, iccoord_tab, is_coordinator, end_date, Convert.ToString(Session["ic"]), Convert.ToString(Session["userid"]));

            // get return notice
            var return_notice = _egrantsAccessService.to_preview(
                act,
                0,
                0,
                user_id,
                login_id,
                last_name,
                first_name,
                middle_name,
                email_address,
                phone_num,
                coordinator_id,
                position_id,
                ic_id,
                egrants_tab,
                mgt_tab,
                admin_tab,
                docman_tab,
                cft_tab,
                dashboard_tab,
                iccoord_tab,
                is_coordinator,
                end_date,
                sessionInfo.Ic,
                sessionInfo.UserId);

            // user data has been updated
            if (return_notice == "done")
            {
                if (applyImpersonationAfterUpdate)
                {
                    if (!IsImpersonationAllowed())
                    {
                        Log.Warning(
                            "Impersonation toggle denied. ActorUserId={ActorUserId}, ActorPositionId={ActorPositionId}, Environment={Environment}, Path={Path}",
                            sessionInfo.UserId,
                            HttpContext.Session.GetInt32("position_id") ?? 0,
                            _environment.EnvironmentName,
                            HttpContext.Request.Path);

                        return Forbid();
                    }

                    if (enableImpersonation)
                    {
                        var normalizedUserId = (string.IsNullOrWhiteSpace(impersonationUserId) ? login_id : impersonationUserId).Trim().ToLowerInvariant();
                        var normalizedIc = (impersonationIc ?? string.Empty).Trim().ToUpperInvariant();

                        HttpContext.Session.SetString(ImpersonationUserIdSessionKey, normalizedUserId);
                        HttpContext.Session.SetString(ImpersonationIcSessionKey, normalizedIc);

                        Log.Information(
                            "Impersonation enabled. ActorUserId={ActorUserId}, TargetUserId={TargetUserId}, TargetIc={TargetIc}, Environment={Environment}, Path={Path}",
                            sessionInfo.UserId,
                            normalizedUserId,
                            normalizedIc,
                            _environment.EnvironmentName,
                            HttpContext.Request.Path);
                    }
                    else
                    {
                        var previousUserId = HttpContext.Session.GetString(ImpersonationUserIdSessionKey);
                        var previousIc = HttpContext.Session.GetString(ImpersonationIcSessionKey);

                        HttpContext.Session.Remove(ImpersonationUserIdSessionKey);
                        HttpContext.Session.Remove(ImpersonationIcSessionKey);

                        Log.Information(
                            "Impersonation cleared. ActorUserId={ActorUserId}, PreviousTargetUserId={PreviousTargetUserId}, PreviousTargetIc={PreviousTargetIc}, Environment={Environment}, Path={Path}",
                            sessionInfo.UserId,
                            previousUserId,
                            previousIc,
                            _environment.EnvironmentName,
                            HttpContext.Request.Path);
                    }

                    HttpContext.Session.Remove("userid");
                    HttpContext.Session.Remove("ic");
                    return Redirect("/");
                }

                // get the first letter from last name
                var first_letter = last_name.Substring(0, 1);
                ViewBag.FirstLetter = first_letter;
                var index_id = _egrantsAccessService.getCharacterIndex(first_letter);

                // return default index
                return this.Index(index_id, 1);
            }

            // user data duplicate and return error message
            ViewBag.ReturnNotice = return_notice;

            // load profiles
            ViewBag.Profiles = _commonService.LoadProfiles();

            // load positions
            ViewBag.Positions = _commonService.LoadPositions();

            // Load Coordinators
            ViewBag.Coordinators = _commonService.LoadCoordinators();
            ViewBag.EnableImpersonation = IsImpersonationAllowed();

            // load user data 
            ViewBag.User = _egrantsAccessService.LoadUsers(
                "search",
                0,
                0,
                user_id,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                0,
                0,
                1,
                0,
                0,
                0,
                0,
                0,
                0,
                0,
                0,
                string.Empty,
                sessionInfo.Ic,
                sessionInfo.UserId);

            return View("~/Views/Admin/EgrantsAccessUpdate.cshtml");
        }

        [HttpPost]
        public IActionResult SetImpersonation(string impersonationUserId, string selectedIc, bool enableImpersonation, string returnUrl = "/")
        {
            var sessionInfo = _sessionInfoService.GetSessionInfo(HttpContext.Session);
            var actorUserId = EntraIdUserResolver.ResolveUserId(HttpContext.User) ?? string.Empty;
            var hasActiveImpersonation = !string.IsNullOrWhiteSpace(HttpContext.Session.GetString(ImpersonationUserIdSessionKey));
            var impersonationActorUserId = HttpContext.Session.GetString(ImpersonationActorUserIdSessionKey) ?? string.Empty;
            var canClearActiveImpersonation = !enableImpersonation
                && hasActiveImpersonation
                && !string.IsNullOrWhiteSpace(impersonationActorUserId)
                && string.Equals(actorUserId, impersonationActorUserId, StringComparison.OrdinalIgnoreCase);

            if (!IsImpersonationAllowed() && !canClearActiveImpersonation)
            {
                Log.Warning(
                    "Impersonation denied. ActorUserId={ActorUserId}, PositionId={PositionId}, Environment={Environment}, Path={Path}",
                    actorUserId,
                    HttpContext.Session.GetInt32("position_id") ?? 0,
                    _environment.EnvironmentName,
                    HttpContext.Request.Path);

                return Forbid();
            }

            if (enableImpersonation)
            {
                var targetUserId = (impersonationUserId ?? string.Empty).Trim().ToLowerInvariant();
                if (string.IsNullOrWhiteSpace(targetUserId))
                {
                    return BadRequest("Impersonation user id is required.");
                }

                var resolvedIc = _egrantsCommon.GetUserIcByUserId(targetUserId);
                if (string.IsNullOrWhiteSpace(resolvedIc))
                {
                    Log.Warning(
                        "Impersonation rejected: target user has no resolvable IC. ActorUserId={ActorUserId}, TargetUserId={TargetUserId}, Path={Path}",
                        actorUserId,
                        targetUserId,
                        HttpContext.Request.Path);

                    return BadRequest("Unable to resolve IC from target user's admin record.");
                }

                HttpContext.Session.SetString(ImpersonationUserIdSessionKey, targetUserId);
                HttpContext.Session.SetString(ImpersonationIcSessionKey, resolvedIc);
                HttpContext.Session.SetString(ImpersonationActorUserIdSessionKey, actorUserId);

                Log.Information(
                    "Impersonation enabled. ActorUserId={ActorUserId}, TargetUserId={TargetUserId}, TargetIc={TargetIc}, Environment={Environment}",
                    sessionInfo.UserId,
                    targetUserId,
                    resolvedIc,
                    _environment.EnvironmentName);
            }
            else
            {
                var oldTargetUser = HttpContext.Session.GetString(ImpersonationUserIdSessionKey);
                var oldTargetIc = HttpContext.Session.GetString(ImpersonationIcSessionKey);
                var previousActorUser = HttpContext.Session.GetString(ImpersonationActorUserIdSessionKey);

                HttpContext.Session.Remove(ImpersonationUserIdSessionKey);
                HttpContext.Session.Remove(ImpersonationIcSessionKey);
                HttpContext.Session.Remove(ImpersonationActorUserIdSessionKey);

                Log.Information(
                    "Impersonation cleared. ActorUserId={ActorUserId}, PreviousTargetUserId={PreviousTargetUserId}, PreviousTargetIc={PreviousTargetIc}, PreviousActorUserId={PreviousActorUserId}, Environment={Environment}",
                    actorUserId,
                    oldTargetUser,
                    oldTargetIc,
                    previousActorUser,
                    _environment.EnvironmentName);
            }

            // force next request to rebuild session identity from current impersonation state
            HttpContext.Session.Remove("userid");
            HttpContext.Session.Remove("ic");

            if (string.IsNullOrWhiteSpace(returnUrl) || !Url.IsLocalUrl(returnUrl))
            {
                returnUrl = "/";
            }

            return Redirect(returnUrl);
        }

        private bool IsImpersonationAllowed()
        {
            var isNonProd = _environment.IsEnvironment("Local")
                || _environment.IsDevelopment()
                || _environment.IsEnvironment("Test");

            var positionId = HttpContext.Session.GetInt32("position_id") ?? 0;
            return isNonProd && positionId >= 2;
        }

        /// <summary>
        /// The to_ create.
        /// </summary>
        /// <param name="act">
        /// The act.
        /// </param>
        /// <param name="active_id">
        /// The active_id.
        /// </param>
        /// <param name="login_id">
        /// The login_id.
        /// </param>
        /// <param name="first_name">
        /// The first_name.
        /// </param>
        /// <param name="last_name">
        /// The last_name.
        /// </param>
        /// <param name="middle_name">
        /// The middle_name.
        /// </param>
        /// <param name="email_address">
        /// The email_address.
        /// </param>
        /// <param name="phone_num">
        /// The phone_num.
        /// </param>
        /// <param name="egrants_tab">
        /// The egrants_tab.
        /// </param>
        /// <param name="mgt_tab">
        /// The mgt_tab.
        /// </param>
        /// <param name="admin_tab">
        /// The admin_tab.
        /// </param>
        /// <param name="docman_tab">
        /// The docman_tab.
        /// </param>
        /// <param name="cft_tab">
        /// The cft_tab.
        /// </param>
        /// <param name="dashboard_tab">
        /// The dashboard_tab.
        /// </param>
        /// <param name="iccoord_tab">
        /// The iccoord_tab.
        /// </param>
        /// <param name="ic_id">
        /// The ic_id.
        /// </param>
        /// <param name="position_id">
        /// The position_id.
        /// </param>
        /// <param name="coordinator_id">
        /// The coordinator_id.
        /// </param>
        /// <param name="is_coordinator">
        /// The is_coordinator.
        /// </param>
        /// <param name="end_date">
        /// The end_date.
        /// </param>
        /// <returns>
        /// The <see cref="ActionResult"/> .
        /// </returns>
        public ActionResult To_Create(
            string act,
            int active_id = 0,
            string login_id = "",
            string first_name = "",
            string last_name = "",
            string middle_name = "",
            string email_address = "",
            string phone_num = "",
            int egrants_tab = 0,
            int mgt_tab = 0,
            int admin_tab = 0,
            int docman_tab = 0,
            int cft_tab = 0,
            int dashboard_tab = 0,
            int iccoord_tab = 0,
            int ic_id = 0,
            int position_id = 0,
            int coordinator_id = 0,
            int is_coordinator = 0,
            string end_date = "")
        {
            var sessionInfo = _sessionInfoService.GetSessionInfo(HttpContext.Session);
            
            // load admin menu list
            ViewBag.AdminMenu = _commonRepository.LoadAdminMenus(sessionInfo.UserId);

            // run db and update user data --commented by Leon 6/4/2019               
            // EgrantsAccess.run_db(act, 0, active_id, 0, login_id, last_name, first_name, middle_name, email_address, phone_num, coordinator_id, position_id, ic_id, egrants_tab, mgt_tab, admin_tab, docman_tab, cft_tab, dashboard_tab, iccoord_tab, is_coordinator, end_date, Convert.ToString(Session["ic"]), Convert.ToString(Session["userid"]));

            // get return notice
            var return_notice = _egrantsAccessService.to_preview(
                act,
                0,
                active_id,
                0,
                login_id,
                last_name,
                first_name,
                middle_name,
                email_address,
                phone_num,
                coordinator_id,
                position_id,
                ic_id,
                egrants_tab,
                mgt_tab,
                admin_tab,
                docman_tab,
                cft_tab,
                dashboard_tab,
                iccoord_tab,
                is_coordinator,
                end_date,
                sessionInfo.Ic,
                sessionInfo.UserId);

            // new user has been created and show index page
            if (return_notice == "done")
            {
                // get the first letter from last name
                var first_letter = last_name.Substring(0, 1);
                ViewBag.FirstLetter = first_letter;
                var index_id = _egrantsAccessService.getCharacterIndex(first_letter);

                // return default index
                return this.Index(index_id, 1);
            }

            // user data duplicate and return error message
            ViewBag.ReturnNotice = return_notice;

            // load profiles
            ViewBag.Profiles = _commonService.LoadProfiles();

            // load positions
            ViewBag.Positions = _commonService.LoadPositions();

            // Load Coordinators
            ViewBag.Coordinators = _commonService.LoadCoordinators();

            // Load user data
            ViewBag.User = null;

            return View("~/Views/Admin/EgrantsAccessCreate.cshtml");
        }

        /// <summary>
        /// The to_ change_ status.
        /// </summary>
        /// <param name="act">
        /// The act.
        /// </param>
        /// <param name="user_id">
        /// The user_id.
        /// </param>
        /// <returns>
        /// The <see cref="ActionResult"/> .
        /// </returns>
        public ActionResult To_Change_Status(string act, int user_id)
        {
            var sessionInfo = _sessionInfoService.GetSessionInfo(HttpContext.Session);
            // run db and update user status
            _egrantsAccessService.run_db(
                act,
                0,
                0,
                user_id,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                0,
                0,
                1,
                0,
                0,
                0,
                0,
                0,
                0,
                0,
                0,
                string.Empty,
                sessionInfo.Ic,
                sessionInfo.UserId);

            return this.To_Search(user_id);
        }

        ///// <summary>
        ///// The to_ load accept.
        ///// </summary>
        ///// <param name="accept_user_id">
        ///// The accept_user_id.
        ///// </param>
        ///// <returns>
        ///// The <see cref="ActionResult"/> .
        ///// </returns>
        //public ActionResult To_LoadAccept(int accept_user_id)
        //{
        //    // load admin menu list
        //    ViewBag.AdminMenu = EgrantsCommon.LoadAdminMenu(Convert.ToString(this.Session["userid"]));

        //    // load profiles
        //    ViewBag.Profiles = EgrantsCommon.LoadProfiles();

        //    // load positions
        //    ViewBag.Positions = EgrantsCommon.LoadPositions();

        //    // Load Coordinators
        //    ViewBag.Coordinators = EgrantsCommon.LoadCoordinators();

        //    // run db and load request  user data                
        //    ViewBag.RequestUser = EgrantsAccess.LoadAccept(
        //        accept_user_id,
        //        Convert.ToString(this.Session["ic"]),
        //        Convert.ToString(this.Session["userid"]));

        //    return View("~/Egrants_Admin/Views/EgrantsAccessRequest.cshtml");
        //}
    }
}